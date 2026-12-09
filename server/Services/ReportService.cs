using System.Text.Json.Serialization;

namespace XbyFund.Data.Services;

// ===== 取数行（Dapper 映射，snake_case↔Pascal）=====

/// <summary>报表用成交行（来自 orders）。</summary>
public sealed class ReportOrderRow
{
    public string ClientId { get; set; } = "";
    public string Symbol { get; set; } = "";
    public string Side { get; set; } = "";       // buy / sell
    public decimal? Price { get; set; }
    public int Volume { get; set; }
    public decimal? FillPrice { get; set; }
    public int FillVolume { get; set; }
    public decimal Fee { get; set; }
    public long? OrderTime { get; set; }
    public long? FillTime { get; set; }
    public string? Note { get; set; }
}

/// <summary>按日聚合的净值（每客户端取当日最后一条，再按日汇总）。</summary>
public sealed class ReportNavDay
{
    public string Day { get; set; } = "";        // yyyy-MM-dd（服务器本地时区）
    public decimal TotalAsset { get; set; }
    public decimal PnlDay { get; set; }
    public decimal PnlTotal { get; set; }
}

/// <summary>持仓行（个股浮盈用）。</summary>
public sealed class ReportPositionRow
{
    public string Symbol { get; set; } = "";
    public string? Name { get; set; }
    public decimal? Pnl { get; set; }
}

// ===== 输出 DTO（snake_case JSON）=====

public sealed class ReportSummaryDto
{
    [JsonPropertyName("total_return_amount")] public decimal? TotalReturnAmount { get; set; }
    [JsonPropertyName("total_return_rate")] public decimal? TotalReturnRate { get; set; }
    [JsonPropertyName("win_rate")] public decimal? WinRate { get; set; }
    [JsonPropertyName("avg_return_rate")] public decimal? AvgReturnRate { get; set; }   // 平均每回合收益率
    [JsonPropertyName("sharpe")] public decimal? Sharpe { get; set; }
    [JsonPropertyName("max_consec_win")] public int MaxConsecWin { get; set; }
    [JsonPropertyName("max_consec_loss")] public int MaxConsecLoss { get; set; }
    [JsonPropertyName("max_trade_gain")] public decimal? MaxTradeGain { get; set; }
    [JsonPropertyName("max_trade_loss")] public decimal? MaxTradeLoss { get; set; }
    [JsonPropertyName("max_drawdown")] public decimal MaxDrawdown { get; set; }
    [JsonPropertyName("round_trips")] public int RoundTrips { get; set; }
    [JsonPropertyName("trade_count")] public int TradeCount { get; set; }
    [JsonPropertyName("total_fee")] public decimal TotalFee { get; set; }
    [JsonPropertyName("cash_mgmt_count")] public int CashMgmtCount { get; set; }
    [JsonPropertyName("cash_mgmt_fee")] public decimal CashMgmtFee { get; set; }
}

public sealed class SymbolPnlDto
{
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("round_trips")] public int RoundTrips { get; set; }
    [JsonPropertyName("win")] public int Win { get; set; }
    [JsonPropertyName("win_rate")] public decimal? WinRate { get; set; }
    [JsonPropertyName("realized_pnl")] public decimal RealizedPnl { get; set; }
    [JsonPropertyName("unrealized_pnl")] public decimal? UnrealizedPnl { get; set; }
    [JsonPropertyName("total_pnl")] public decimal TotalPnl { get; set; }
}

/// <summary>账户汇总（持仓明细的按账户小计 + 用于总汇总）。</summary>
public sealed class AccountSummaryDto
{
    [JsonPropertyName("client_id")] public string ClientId { get; set; } = "";
    [JsonPropertyName("client_name")] public string? ClientName { get; set; }
    [JsonPropertyName("market_value")] public decimal MarketValue { get; set; }  // 持仓总市值
    [JsonPropertyName("net_value")] public decimal NetValue { get; set; }         // 账户净值(总资产)
    [JsonPropertyName("available")] public decimal Available { get; set; }        // 现金可用
    [JsonPropertyName("buy_power")] public decimal BuyPower { get; set; }         // 可用买入资金(现金+融资购买力)
    [JsonPropertyName("pnl_total")] public decimal PnlTotal { get; set; }         // 累计盈亏
    [JsonPropertyName("pnl_day")] public decimal PnlDay { get; set; }             // 当日盈亏
    [JsonPropertyName("pos_pnl")] public decimal PosPnl { get; set; }             // 持仓浮盈(Σ)
}

public sealed class CalendarCellDto
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";    // 2026 / 2026-06 / 2026-06-15
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("pnl")] public decimal Pnl { get; set; }          // 区间收益额
    [JsonPropertyName("rate")] public decimal? Rate { get; set; }       // 区间收益率（0~1）
}

/// <summary>报表指标计算（纯函数，无 DB / 无策略逻辑）。FIFO 配对算回合盈亏，净值序列算夏普/回撤/收益日历。</summary>
public static class ReportService
{
    public readonly record struct RoundTrip(string Symbol, decimal Pnl, decimal Cost, long CloseTime);

    private sealed class Lot { public int Vol; public decimal Price; public decimal FeePerShare; }

    /// <summary>FIFO 配对每只股票的买/卖成回合（已实现盈亏）。自动过滤国债逆回购（204001/131810/XBY_REPO），防止污染股票策略绩效。</summary>
    public static List<RoundTrip> MatchFifo(IEnumerable<ReportOrderRow> orders)
    {
        var result = new List<RoundTrip>();
        var equityOrders = orders.Where(o => !OrderReconciler.IsCashManagementOrder(o.Symbol, o.Note));
        foreach (var g in equityOrders.GroupBy(o => (o.ClientId, o.Symbol)))
        {
            var ordered = g.OrderBy(o => o.OrderTime ?? o.FillTime ?? 0L)
                           .ThenBy(o => (o.Side ?? "").ToLowerInvariant() == "buy" ? 0 : 1).ToList();
            var lots = new Queue<Lot>();
            foreach (var o in ordered)
            {
                int vol = o.FillVolume > 0 ? o.FillVolume : o.Volume;
                if (vol <= 0) continue;
                decimal price = o.FillPrice ?? o.Price ?? 0m;
                decimal feePerShare = vol > 0 ? o.Fee / vol : 0m;
                var side = (o.Side ?? "").ToLowerInvariant();
                if (side == "buy")
                {
                    lots.Enqueue(new Lot { Vol = vol, Price = price, FeePerShare = feePerShare });
                }
                else if (side == "sell")
                {
                    int remaining = vol;
                    decimal pnl = 0m;
                    decimal cost = 0m;               // buy-side cost basis of matched shares (for return rate)
                    bool any = false;
                    while (remaining > 0 && lots.Count > 0)
                    {
                        var lot = lots.Peek();
                        int m = Math.Min(remaining, lot.Vol);
                        pnl += (price - lot.Price) * m - lot.FeePerShare * m - feePerShare * m;
                        cost += lot.Price * m;
                        lot.Vol -= m;
                        remaining -= m;
                        any = true;
                        if (lot.Vol == 0) lots.Dequeue();
                    }
                    if (any) result.Add(new RoundTrip(o.Symbol, pnl, cost, o.FillTime ?? o.OrderTime ?? 0L));
                }
            }
        }
        return result;
    }

    public static ReportSummaryDto Summary(IReadOnlyList<ReportOrderRow> orders, IReadOnlyList<ReportNavDay> nav,
        IReadOnlyList<ReportPositionRow>? positions = null)
    {
        var cashMgmt = orders.Where(o => OrderReconciler.IsCashManagementOrder(o.Symbol, o.Note)).ToList();
        var equityOrders = orders.Where(o => !OrderReconciler.IsCashManagementOrder(o.Symbol, o.Note)).ToList();
        var trips = MatchFifo(equityOrders).OrderBy(t => t.CloseTime).ToList();
        var dto = new ReportSummaryDto
        {
            RoundTrips = trips.Count,
            TradeCount = equityOrders.Count,
            TotalFee = equityOrders.Sum(o => o.Fee),
            CashMgmtCount = cashMgmt.Count,
            CashMgmtFee = cashMgmt.Sum(o => o.Fee),
        };

        // 总收益额 = 已实现盈亏(所有平仓回合 FIFO) + 未实现浮盈(当前持仓)。
        // 【修复】原先只取账户快照 pnl_total，而客户端上报的 pnl_total 只含当前持仓浮盈
        // (float_sum)、不含已平仓的已实现盈亏 -> 平仓后的收益从统计里消失。现改为报表层
        // 自算：realized(平仓回合) + unrealized(持仓浮盈)，把已平仓的盈亏纳入。
        decimal realized = trips.Sum(t => t.Pnl);
        decimal unrealized = positions?.Sum(p => p.Pnl ?? 0m) ?? 0m;
        dto.TotalReturnAmount = realized + unrealized;
        // 总收益率 = 总收益额 / 本金(= 最新净值 - 总收益额)。需最新净值(账户快照)才能算率。
        if (nav.Count > 0)
        {
            var principal = nav[^1].TotalAsset - dto.TotalReturnAmount;
            dto.TotalReturnRate = principal > 0 ? dto.TotalReturnAmount / principal : (decimal?)null;
        }

        // 回合相关
        if (trips.Count > 0)
        {
            int win = trips.Count(t => t.Pnl > 0);
            dto.WinRate = (decimal)win / trips.Count;
            var rated = trips.Where(t => t.Cost > 0m).ToList();   // avg per-round-trip return rate
            dto.AvgReturnRate = rated.Count > 0 ? rated.Average(t => t.Pnl / t.Cost) : (decimal?)null;
            // 最大单笔收益=只在盈利回合(Pnl>0)里取 Max；最大单笔亏损=只在亏损回合(Pnl<0)里取 Min。
            // 无盈利/亏损回合时对应值为 0（修复：原先 Max/Min 不分符号，全为盈利回合时「最大亏损」
            // 会误显示成最小的那笔盈利，如只有一笔 +758.81 时收益/亏损同显 +758.81）。
            var gains = trips.Where(t => t.Pnl > 0m).Select(t => t.Pnl).ToList();
            var losses = trips.Where(t => t.Pnl < 0m).Select(t => t.Pnl).ToList();
            dto.MaxTradeGain = gains.Count > 0 ? gains.Max() : 0m;
            dto.MaxTradeLoss = losses.Count > 0 ? losses.Min() : 0m;
            (dto.MaxConsecWin, dto.MaxConsecLoss) = Streaks(trips.Select(t => t.Pnl));
        }

        // 回撤 + 夏普（按日净值）
        dto.MaxDrawdown = MaxDrawdown(nav.Select(n => n.TotalAsset));
        dto.Sharpe = Sharpe(nav.Select(n => n.TotalAsset).ToList());
        return dto;
    }

    public static List<SymbolPnlDto> PerSymbol(IReadOnlyList<ReportOrderRow> orders, IReadOnlyList<ReportPositionRow> positions,
        IReadOnlyDictionary<string, string>? names = null)
    {
        var trips = MatchFifo(orders);
        var posBySym = positions
            .GroupBy(p => p.Symbol)
            .ToDictionary(g => g.Key, g => (name: g.Select(x => x.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n)),
                                            pnl: g.Sum(x => x.Pnl ?? 0m)));

        var map = new Dictionary<string, SymbolPnlDto>();
        foreach (var t in trips)
        {
            if (!map.TryGetValue(t.Symbol, out var s))
                map[t.Symbol] = s = new SymbolPnlDto { Symbol = t.Symbol };
            s.RoundTrips++;
            if (t.Pnl > 0) s.Win++;
            s.RealizedPnl += t.Pnl;
        }
        // 合并持仓浮盈（含只有持仓、无平仓回合的股票）
        foreach (var kv in posBySym)
        {
            if (!map.TryGetValue(kv.Key, out var s))
                map[kv.Key] = s = new SymbolPnlDto { Symbol = kv.Key };
            s.UnrealizedPnl = kv.Value.pnl;
            if (string.IsNullOrEmpty(s.Name)) s.Name = kv.Value.name;
        }
        foreach (var s in map.Values)
        {
            // 名称优先用持仓名；缺失则查 名称表(positions∪signals)；再缺则留空（前端显示代码）
            if (string.IsNullOrEmpty(s.Name) && names != null && names.TryGetValue(s.Symbol, out var nm)) s.Name = nm;
            s.WinRate = s.RoundTrips > 0 ? (decimal)s.Win / s.RoundTrips : (decimal?)null;
            s.TotalPnl = s.RealizedPnl + (s.UnrealizedPnl ?? 0m);
        }
        return map.Values.OrderByDescending(s => s.TotalPnl).ToList();
    }

    /// <summary>收益日历：scope = year / month / day。day 需 year+month；month 需 year。</summary>
    public static List<CalendarCellDto> Calendar(IReadOnlyList<ReportNavDay> nav, string scope, int? year, int? month)
    {
        // 解析日 → (date, pnl, startAsset)
        var days = new List<(DateTime Date, decimal Pnl, decimal StartAsset)>();
        foreach (var n in nav)
        {
            if (!DateTime.TryParse(n.Day, out var d)) continue;
            days.Add((d.Date, n.PnlDay, n.TotalAsset - n.PnlDay));
        }
        days = days.OrderBy(x => x.Date).ToList();

        IEnumerable<IGrouping<string, (DateTime Date, decimal Pnl, decimal StartAsset)>> groups;
        Func<string, string> labeler;
        switch ((scope ?? "month").ToLowerInvariant())
        {
            case "year":
                groups = days.GroupBy(x => x.Date.Year.ToString("D4"));
                labeler = k => k + " 年";
                break;
            case "day":
                var ds = days.Where(x => (year == null || x.Date.Year == year) && (month == null || x.Date.Month == month));
                groups = ds.GroupBy(x => x.Date.ToString("yyyy-MM-dd"));
                labeler = k => k.Substring(8) + " 日";
                break;
            default: // month
                var ms = days.Where(x => year == null || x.Date.Year == year);
                groups = ms.GroupBy(x => x.Date.ToString("yyyy-MM"));
                labeler = k => int.Parse(k.Substring(5)) + " 月";
                break;
        }

        var cells = new List<CalendarCellDto>();
        foreach (var g in groups.OrderBy(g => g.Key))
        {
            var rows = g.OrderBy(x => x.Date).ToList();
            decimal pnl = rows.Sum(x => x.Pnl);
            decimal startAsset = rows[0].StartAsset;
            cells.Add(new CalendarCellDto
            {
                Key = g.Key,
                Label = labeler(g.Key),
                Pnl = pnl,
                Rate = startAsset > 0 ? pnl / startAsset : (decimal?)null
            });
        }
        return cells;
    }

    // ===== 内部计算 =====

    private static (int win, int loss) Streaks(IEnumerable<decimal> pnls)
    {
        int maxW = 0, maxL = 0, curW = 0, curL = 0;
        foreach (var p in pnls)
        {
            if (p > 0) { curW++; curL = 0; if (curW > maxW) maxW = curW; }
            else if (p < 0) { curL++; curW = 0; if (curL > maxL) maxL = curL; }
            else { curW = 0; curL = 0; }
        }
        return (maxW, maxL);
    }

    private static decimal MaxDrawdown(IEnumerable<decimal> equity)
    {
        decimal peak = 0, maxDd = 0;
        foreach (var v in equity)
        {
            if (v > peak) peak = v;
            if (peak > 0) { var dd = (peak - v) / peak; if (dd > maxDd) maxDd = dd; }
        }
        return maxDd;
    }

    /// <summary>夏普 = 日收益率均值/样本标准差 × √252（无风险=0）。不足 2 日或波动为 0 返回 null。</summary>
    private static decimal? Sharpe(IReadOnlyList<decimal> equity)
    {
        if (equity.Count < 2) return null;
        var rets = new List<double>(equity.Count - 1);
        for (int i = 1; i < equity.Count; i++)
        {
            double prev = (double)equity[i - 1];
            if (prev <= 0) continue;
            rets.Add((double)equity[i] / prev - 1.0);
        }
        if (rets.Count < 2) return null;
        double mean = rets.Average();
        double var = rets.Sum(r => (r - mean) * (r - mean)) / (rets.Count - 1);
        double sd = Math.Sqrt(var);
        if (sd <= 1e-12) return null;
        double sharpe = mean / sd * Math.Sqrt(252.0);
        return (decimal)Math.Round(sharpe, 3);
    }
}
