using System.Text.Json;
using Dapper;
using XbyFund.Core.Contracts;
using XbyFund.Data.Services;

namespace XbyFund.Data.Repositories;

/// <summary>客户端上报数据落库（幂等：scan/orders 去重，positions 全量替换，account/signals/logs 追加）。</summary>
public sealed class IngestRepository
{
    private readonly MySqlConnectionFactory _f;
    private readonly ReportSummaryCache _reportCache;
    public IngestRepository(MySqlConnectionFactory f, ReportSummaryCache reportCache)
    { _f = f; _reportCache = reportCache; }

    public async Task SaveScanAsync(string clientId, ScanReport r, long nowMs)
    {
        var hits = r.Items.Count(it => it.TryGetProperty("actionable", out var a) &&
                                       a.ValueKind == JsonValueKind.True);
        var itemsJson = JsonSerializer.Serialize(r.Items);
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO scan_snapshots (client_id, bar_time, scanned, hits, items, created_at)
            VALUES (@clientId, @barTime, @scanned, @hits, CAST(@itemsJson AS JSON), @nowMs)
            ON DUPLICATE KEY UPDATE scanned=VALUES(scanned), hits=VALUES(hits),
                                    items=VALUES(items), created_at=VALUES(created_at)
            """, new { clientId, barTime = r.BarTime, scanned = r.Scanned, hits, itemsJson, nowMs });
    }

    public async Task SaveSignalsAsync(string clientId, SignalsReport r, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        foreach (var s in r.Signals)
        {
            // 每条带自身 bar_time（动作信号流）；旧客户端只发外层 bar_time -> 回退。
            var barTime = s.BarTime > 0 ? s.BarTime : r.BarTime;
            // 去重（migration 011）：唯一键 (client_id, symbol, bar_time, action, reason)
            // —— 全是精确值(整数/字符串)，不含易失精度的 DECIMAL，MySQL 按库内值比较，
            // 稳定幂等。客户端每次全量重报时间线，完全相同(同 bar+动作+reason)只更新可变
            // 字段不新增；同 bar 不同 reason(ATR止损 vs 到价止损)、不同 bar 的止损上移 各自
            // 保留(完整变化过程)。
            await c.ExecuteAsync("""
                INSERT INTO signals (client_id, bar_time, symbol, name, side, action,
                                     qty, qty_ratio, base_total, base_avail,
                                     reason, entry, sl, prev_sl, tp,
                                     no_tp, atr, executed, blocked_reason, order_ref, source_client_id, created_at)
                VALUES (@clientId, @barTime, @Symbol, @Name, @Side, @Action,
                        @Qty, @QtyRatio, @BaseTotal, @BaseAvail,
                        @Reason, @Entry, @Sl, @PrevSl, @Tp,
                        @noTp, @Atr, @executed, @BlockedReason, @OrderRef, @SourceClientId, @nowMs)
                ON DUPLICATE KEY UPDATE
                    name=VALUES(name), side=VALUES(side), qty=VALUES(qty),
                    qty_ratio=VALUES(qty_ratio), base_total=VALUES(base_total),
                    base_avail=VALUES(base_avail),
                    entry=VALUES(entry), sl=VALUES(sl), prev_sl=VALUES(prev_sl), tp=VALUES(tp),
                    no_tp=VALUES(no_tp), atr=VALUES(atr), executed=VALUES(executed),
                    blocked_reason=VALUES(blocked_reason), order_ref=VALUES(order_ref)
                """, new
            {
                clientId, barTime, s.Symbol, s.Name, s.Side,
                Action = s.Action ?? "", s.Qty, s.QtyRatio, s.BaseTotal, s.BaseAvail,
                s.Reason, s.Entry, s.Sl, s.PrevSl, s.Tp,
                noTp = s.NoTp, s.Atr, executed = s.Executed, s.BlockedReason, s.OrderRef, s.SourceClientId, nowMs
            });
        }
    }

    /// <summary>持仓全量快照：替换该客户端全部持仓行。</summary>
    public async Task ReplacePositionsAsync(string clientId, PositionsReport r)
    {
        await using var c = await _f.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        try
        {
            await c.ExecuteAsync("DELETE FROM positions WHERE client_id=@clientId",
                new { clientId }, tx);
            foreach (var p in r.Positions)
            {
                await c.ExecuteAsync("""
                    INSERT INTO positions (client_id, symbol, name, volume, can_use_volume, avg_cost,
                                           price, market_value, pnl, pnl_pct, day_pnl, open_date, system_managed, bar_time)
                    VALUES (@clientId, @Symbol, @Name, @Volume, @CanUseVolume, @AvgCost,
                            @Price, @MarketValue, @Pnl, @PnlPct, @DayPnl, @OpenDate, @SystemManaged, @barTime)
                    """, new
                {
                    clientId, p.Symbol, p.Name, p.Volume, p.CanUseVolume, p.AvgCost,
                    p.Price, p.MarketValue, p.Pnl, p.PnlPct, p.DayPnl, p.OpenDate,
                    SystemManaged = p.SystemManaged ? 1 : 0, barTime = r.BarTime
                }, tx);
            }
            // ---- 策略回合对账（持仓是全量快照，可据此结束回合）----
            var now = r.BarTime > 0 ? r.BarTime : 0;
            // 客户端报告 round_active 的持仓 → 确保有活动回合（回合可能由客户端落盘恢复而非本会话下单）。
            foreach (var p in r.Positions.Where(p => p.RoundActive && p.Volume > 0))
                await OpenOrContinueRoundAsync(c, clientId, p.Symbol, "", now > 0 ? now : 0, tx);
            // 活动回合但该股已不在持仓(清零) → 结束回合(active=0)。
            var heldNonZero = r.Positions.Where(p => p.Volume > 0).Select(p => p.Symbol).ToList();
            await c.ExecuteAsync($"""
                UPDATE strategy_rounds SET active=0, closed_ms=@now, updated_ms=@now
                WHERE client_id=@clientId AND active=1
                  AND symbol NOT IN @held
                """, new { clientId, now, held = heldNonZero.Count > 0 ? heldNonZero : new List<string> { "\0" } }, tx);
            await tx.CommitAsync();
        }
        catch { await tx.RollbackAsync(); throw; }
        _reportCache.Invalidate();   // 持仓变化影响报表浮盈/汇总
    }

    public async Task UpsertOrdersAsync(string clientId, OrdersReport r, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        foreach (var o in r.Orders)
        {
            await c.ExecuteAsync("""
                INSERT INTO orders (client_id, order_ref, symbol, name, side, price, volume, status,
                                    order_time, fill_time, fill_price, fill_volume, fee, origin, note, order_sysid, created_at)
                VALUES (@clientId, @OrderRef, @Symbol, @Name, @Side, @Price, @Volume, @Status,
                        @OrderTime, @FillTime, @FillPrice, @FillVolume, @Fee, @Origin, @Note, @OrderSysid, @nowMs)
                ON DUPLICATE KEY UPDATE status=VALUES(status), fill_time=VALUES(fill_time),
                    fill_price=VALUES(fill_price), fill_volume=VALUES(fill_volume), fee=VALUES(fee),
                    note=VALUES(note), name=COALESCE(VALUES(name), name),
                    order_sysid=COALESCE(NULLIF(VALUES(order_sysid),''), order_sysid),
                    -- side 也更新：信用账户卖出曾因 m_nDirection 恒=48 被错记成 buy，客户端改用
                    -- m_nOffsetFlag 判定后，重启回填会以正确 side 重报 -> 这里更新修正历史错记的卖腿。
                    side=VALUES(side),
                    price=VALUES(price)   -- 追价重挂会更新同一行的挂单价
                """, new
            {
                clientId, o.OrderRef, o.Symbol, o.Name, o.Side, o.Price, o.Volume, o.Status,
                o.OrderTime, o.FillTime, o.FillPrice, o.FillVolume, o.Fee, o.Origin, o.Note,
                OrderSysid = o.OrderSysid ?? "", nowMs
            });

            // 策略买单（自身下单意图 origin!='broker' 的 buy，或券商成交 remark='XBY' 的 buy）
            // → 开/续该股的策略回合（active=1）并并入订单编号。卖单/拒单/失败行不开回合。
            var isStrategyBuy = string.Equals(o.Side, "buy", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(o.Status, "rejected", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(o.Status, "canceled", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(o.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                && (!string.Equals(o.Origin, "broker", StringComparison.OrdinalIgnoreCase) || o.Strategy);
            if (isStrategyBuy)
                await OpenOrContinueRoundAsync(c, clientId, o.Symbol, o.OrderSysid ?? "", nowMs);
        }
        _reportCache.Invalidate();   // 新成交/委托影响已实现盈亏与个股盈亏
    }

    /// <summary>开/续一只票的策略回合：无活动回合则新建(round_id+1)，有则并入订单编号。</summary>
    private static async Task OpenOrContinueRoundAsync(System.Data.Common.DbConnection c,
        string clientId, string symbol, string sysid, long nowMs,
        System.Data.Common.DbTransaction? tx = null)
    {
        if (string.IsNullOrEmpty(symbol)) return;
        var active = await c.QueryFirstOrDefaultAsync<dynamic>("""
            SELECT id, order_sysids FROM strategy_rounds
            WHERE client_id=@clientId AND symbol=@symbol AND active=1
            ORDER BY round_id DESC LIMIT 1
            """, new { clientId, symbol }, tx);
        if (active == null)
        {
            var maxRound = await c.ExecuteScalarAsync<int?>("""
                SELECT MAX(round_id) FROM strategy_rounds WHERE client_id=@clientId AND symbol=@symbol
                """, new { clientId, symbol }, tx) ?? 0;
            var sysids = string.IsNullOrEmpty(sysid) ? "[]"
                : JsonSerializer.Serialize(new[] { sysid });
            await c.ExecuteAsync("""
                INSERT INTO strategy_rounds (client_id, symbol, round_id, opened_ms, active, order_sysids, updated_ms)
                VALUES (@clientId, @symbol, @round, @nowMs, 1, @sysids, @nowMs)
                """, new { clientId, symbol, round = maxRound + 1, nowMs, sysids }, tx);
        }
        else if (!string.IsNullOrEmpty(sysid))
        {
            var existing = (string?)((IDictionary<string, object>)active)["order_sysids"] ?? "[]";
            List<string> ids;
            try { ids = JsonSerializer.Deserialize<List<string>>(existing) ?? new(); }
            catch { ids = new(); }
            if (!ids.Contains(sysid))
            {
                ids.Add(sysid);
                await c.ExecuteAsync("""
                    UPDATE strategy_rounds SET order_sysids=@sysids, updated_ms=@nowMs WHERE id=@id
                    """, new { sysids = JsonSerializer.Serialize(ids), nowMs, id = (long)((IDictionary<string, object>)active)["id"] }, tx);
            }
        }
    }

    public async Task SaveAccountAsync(string clientId, AccountReport r)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO account_snapshots (client_id, total_asset, available, buy_power, market_value,
                                           pnl_day, pnl_total, bar_time)
            VALUES (@clientId, @TotalAsset, @Available, @BuyPower, @MarketValue, @PnlDay, @PnlTotal, @BarTime)
            ON DUPLICATE KEY UPDATE total_asset=VALUES(total_asset), available=VALUES(available),
                buy_power=VALUES(buy_power), market_value=VALUES(market_value),
                pnl_day=VALUES(pnl_day), pnl_total=VALUES(pnl_total)
            """, new
        {
            clientId, r.TotalAsset, r.Available,
            // clamp: guard against a stray sentinel (DBL_MAX) overflowing DECIMAL(18,2).
            BuyPower = (decimal)Math.Clamp(double.IsFinite(r.BuyPower) ? r.BuyPower : 0.0, 0.0, 1e15),
            r.MarketValue, r.PnlDay, r.PnlTotal, r.BarTime
        });
        _reportCache.Invalidate();   // 账户净值/当日盈亏更新
    }

    public async Task SaveLogsAsync(string clientId, LogsReport r)
    {
        await using var c = await _f.OpenAsync();
        foreach (var l in r.Logs)
        {
            await c.ExecuteAsync("""
                INSERT INTO client_logs (client_id, level, tag, message, ts)
                VALUES (@clientId, @Level, @Tag, @Message, @Ts)
                """, new { clientId, l.Level, l.Tag, l.Message, l.Ts });
        }
    }
}
