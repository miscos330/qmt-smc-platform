using Dapper;
using Microsoft.Extensions.Options;
using XbyFund.Core.Options;
using XbyFund.Data.Services;

namespace XbyFund.Data.Repositories;

/// <summary>Web/WPF 只读查询（展示用，数据来自 MySQL 中客户端上报结果，不含策略逻辑）。</summary>
public sealed class ReadRepository
{
    private readonly MySqlConnectionFactory _f;
    private readonly long _timeoutMs;

    public ReadRepository(MySqlConnectionFactory f, IOptions<ServerOptions> opt)
    {
        _f = f;
        _timeoutMs = Math.Max(1, opt.Value.HeartbeatTimeoutSec) * 1000L;
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // 实时在线判定：disabled 优先；无心跳或超时 → offline；否则 online。
    private const string StatusExpr = """
        CASE WHEN c.status='disabled' THEN 'disabled'
             WHEN c.last_seen IS NULL OR (@nowMs - c.last_seen) > @timeoutMs THEN 'offline'
             ELSE 'online' END
        """;

    /// <summary>客户端连接情况表（状态实时判定 + 延迟ms + 最新资产）。</summary>
    public async Task<IReadOnlyList<dynamic>> ClientRowsAsync(string? onlyAccount = null)
    {
        await using var c = await _f.OpenAsync();
        var where = onlyAccount is null ? "" : "WHERE c.account=@onlyAccount";
        var sql = $"""
            SELECT c.client_id, c.account, c.name, c.client_type, c.authorized,
                   {StatusExpr} AS status,
                   c.last_seen, c.last_rtt_ms AS latency_ms, c.client_version,
                   u.id AS user_id, u.username, u.status AS account_status, u.expire_at,
                   cf.running, cf.capital_limit, cf.per_stock_limit, cf.no_order_after,
                   cf.offline_policy, cf.config_version,
                   JSON_EXTRACT(cf.strategy_params,'$.program_use_ratio') AS program_use_ratio,
                   a.total_asset, a.available, a.market_value, a.pnl_day, a.pnl_total,
                   (SELECT COUNT(*) FROM positions p WHERE p.client_id=c.client_id) AS pos_count
            FROM clients c
            LEFT JOIN users u ON u.account=c.account
            LEFT JOIN client_config cf ON cf.client_id=c.client_id
            LEFT JOIN account_snapshots a ON a.id=
                 (SELECT id FROM account_snapshots WHERE client_id=c.client_id
                  ORDER BY bar_time DESC, id DESC LIMIT 1)
            {where}
            ORDER BY c.created_at DESC
            """;
        return (await c.QueryAsync(sql, new { onlyAccount, nowMs = NowMs(), timeoutMs = _timeoutMs })).AsList();
    }

    public async Task<dynamic?> ClientRowAsync(string clientId)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstOrDefaultAsync($"""
            SELECT c.client_id, c.account, c.name, c.client_type, c.authorized,
                   {StatusExpr} AS status,
                   c.last_seen, c.last_rtt_ms AS latency_ms, c.client_version,
                   u.id AS user_id, u.username, u.status AS account_status, u.expire_at,
                   cf.running, cf.capital_limit, cf.per_stock_limit, cf.no_order_after,
                   cf.offline_policy, cf.strategy_params, cf.config_version
            FROM clients c
            LEFT JOIN users u ON u.account=c.account
            LEFT JOIN client_config cf ON cf.client_id=c.client_id
            WHERE c.client_id=@clientId
            """, new { clientId, nowMs = NowMs(), timeoutMs = _timeoutMs });
    }

    /// <summary>账户净值/盈亏时序（净值曲线、回撤、当日分时；Web 端用）。</summary>
    public async Task<IReadOnlyList<dynamic>> AccountSeriesAsync(string clientId, long? fromMs, long? toMs)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT bar_time, total_asset, available, market_value, pnl_day, pnl_total
            FROM account_snapshots
            WHERE client_id=@clientId
              AND (@fromMs IS NULL OR bar_time>=@fromMs)
              AND (@toMs IS NULL OR bar_time<=@toMs)
            ORDER BY bar_time
            """, new { clientId, fromMs, toMs })).AsList();
    }

    public async Task<IReadOnlyList<dynamic>> PositionsAsync(string clientId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT symbol, name, volume, can_use_volume, avg_cost, price, market_value, pnl, pnl_pct, day_pnl, open_date
            FROM positions WHERE client_id=@clientId ORDER BY market_value DESC
            """, new { clientId })).AsList();
    }

    /// <summary>持有某股(可用量>0)的客户端 id 列表 -> 全局人工卖出/平仓只发给持有者。</summary>
    public async Task<IReadOnlyList<string>> HoldersOfAsync(string symbol)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<string>("""
            SELECT DISTINCT client_id FROM positions
            WHERE symbol=@symbol AND can_use_volume > 0
            """, new { symbol })).AsList();
    }

    public async Task<IReadOnlyList<dynamic>> OrdersAsync(string clientId, int limit = 200)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT order_ref, symbol, name, side, price, volume, status, order_time, fill_time,
                   fill_price, fill_volume, fee, origin, note
            FROM orders WHERE client_id=@clientId ORDER BY COALESCE(order_time,created_at) DESC LIMIT @limit
            """, new { clientId, limit })).AsList();
    }

    /// <summary>信号历史（动作分类流：entry/add/trail_stop/stop_loss/close）。
    /// clientId=null -> 全局(AdminOnly)；symbol 可选过滤。按 bar_time 倒序。</summary>
    public async Task<IReadOnlyList<dynamic>> SignalHistoryAsync(string? clientId, string? symbol, int limit = 300)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT client_id, bar_time, symbol, name, side, action,
                   entry, sl, prev_sl, tp, qty, qty_ratio, base_total, base_avail, reason, executed,
                   blocked_reason
            FROM signals
            WHERE (@clientId IS NULL OR client_id=@clientId)
              AND (@symbol IS NULL OR symbol LIKE CONCAT('%', @symbol, '%'))
            ORDER BY bar_time DESC, id DESC LIMIT @limit
            """, new { clientId, symbol, limit })).AsList();
    }

    /// <summary>清除信号记录：cutoff 为 null=全部清空；否则删除 bar_time &lt; cutoff（更早的）。</summary>
    public async Task<int> DeleteSignalsAsync(long? cutoff)
    {
        await using var c = await _f.OpenAsync();
        if (cutoff is null)
            return await c.ExecuteAsync("DELETE FROM signals");
        return await c.ExecuteAsync("DELETE FROM signals WHERE bar_time < @cutoff", new { cutoff });
    }

    /// <summary>自动做T信号行（dt_sell/dt_buy），bar_time 为 ms 纪元；按 客户+代码+时间 升序，
    /// 供顺序配对（卖→买回）。cutoffMs 限制最近一段时间（默认调用方传最近 1 年）。</summary>
    public async Task<IReadOnlyList<dynamic>> DailyTRowsAsync(string? clientId, long cutoffMs, string[] actions)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT client_id, bar_time, symbol, name, action,
                   entry AS price, qty, executed
            FROM signals
            WHERE action IN @actions
              AND bar_time >= @cutoffMs
              AND (@clientId IS NULL OR client_id=@clientId)
            ORDER BY symbol, bar_time, id
            """, new { clientId, cutoffMs, actions })).AsList();
    }

    /// <summary>清空自动做T记录（signals 中给定 action 集）。clientId 空=全部客户。</summary>
    public async Task<int> DeleteDailyTAsync(string? clientId, string[] actions)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteAsync(
            "DELETE FROM signals WHERE action IN @actions AND (@clientId IS NULL OR client_id=@clientId)",
            new { clientId, actions });
    }

    public async Task<string?> LatestScanItemsAsync(string clientId)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstOrDefaultAsync<string?>("""
            SELECT items FROM scan_snapshots WHERE client_id=@clientId ORDER BY bar_time DESC LIMIT 1
            """, new { clientId });
    }

    /// <summary>全局汇总（管理员看板）：各客户端最新资产求和 + 实时在线数。</summary>
    public async Task<dynamic> GlobalSummaryAsync()
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstAsync($"""
            SELECT
              (SELECT COUNT(*) FROM clients) AS total_clients,
              (SELECT COUNT(*) FROM clients c
                 WHERE c.status<>'disabled' AND c.last_seen IS NOT NULL
                   AND (@nowMs - c.last_seen) <= @timeoutMs) AS online_clients,
              COALESCE(SUM(a.total_asset),0) AS total_asset,
              COALESCE(SUM(a.pnl_day),0) AS pnl_day,
              COALESCE(SUM(a.pnl_total),0) AS pnl_total
            FROM clients c
            LEFT JOIN account_snapshots a ON a.id=
                 (SELECT id FROM account_snapshots WHERE client_id=c.client_id
                  ORDER BY bar_time DESC, id DESC LIMIT 1)
            """, new { nowMs = NowMs(), timeoutMs = _timeoutMs });
    }

    public async Task<IReadOnlyList<dynamic>> OperationLogsAsync(int limit = 200)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT o.ts, u.username, o.client_id, o.action, o.detail, o.ip
            FROM operation_logs o LEFT JOIN users u ON u.id=o.user_id
            ORDER BY o.ts DESC LIMIT @limit
            """, new { limit })).AsList();
    }

    /// <summary>客户端上报的策略日志（client_logs，含客户名）。供「策略日志」视图远程调试。</summary>
    public async Task<IReadOnlyList<dynamic>> ClientLogsAsync(string? clientId, long? fromMs, long? toMs, string? level, int limit = 500)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT cl.name AS client_name, g.client_id, g.level, g.tag, g.message, g.ts
            FROM client_logs g LEFT JOIN clients cl ON cl.client_id=g.client_id
            WHERE (@clientId IS NULL OR g.client_id=@clientId)
              AND (@fromMs IS NULL OR g.ts>=@fromMs)
              AND (@toMs IS NULL OR g.ts<=@toMs)
              AND (@level IS NULL OR g.level=@level)
            ORDER BY g.ts DESC LIMIT @limit
            """, new { clientId, fromMs, toMs, level, limit })).AsList();
    }

    /// <summary>今日成交（含客户名）。fromMs=当日本地零点；clientId=null 则全部账户。</summary>
    public async Task<IReadOnlyList<dynamic>> OrdersTodayAsync(long fromMs, string? clientId = null)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT cl.name AS client_name, o.client_id, o.symbol,
                   COALESCE(NULLIF(o.name,''), nm.nm) AS stock_name, o.side, o.price, o.volume,
                   o.status, o.order_time, o.fill_price, o.fill_volume, o.fee, o.origin, o.note
            FROM orders o LEFT JOIN clients cl ON cl.client_id=o.client_id
            LEFT JOIN (
              SELECT symbol, MAX(name) AS nm FROM (
                SELECT symbol, name FROM orders WHERE name IS NOT NULL AND name<>''
                UNION ALL SELECT symbol, name FROM signals WHERE name IS NOT NULL AND name<>''
                UNION ALL SELECT stock_code AS symbol, stock_name AS name FROM stock_picks WHERE stock_name IS NOT NULL AND stock_name<>''
              ) z GROUP BY symbol
            ) nm ON nm.symbol=o.symbol
            WHERE COALESCE(o.order_time, o.created_at) >= @fromMs
              AND o.origin <> 'broker'                  -- 首页今日成交=策略操作(券商成交在买卖记录页切换查看)
              AND (@clientId IS NULL OR o.client_id=@clientId)
            ORDER BY COALESCE(o.order_time,o.created_at) DESC LIMIT 500
            """, new { fromMs, clientId })).AsList();
    }

    /// <summary>买卖记录查询（含客户名）。source: strategy=策略意图(非broker,默认) / broker=券商成交 / all=全部。</summary>
    public async Task<IReadOnlyList<dynamic>> OrdersSearchAsync(string? clientId, long? fromMs, long? toMs, string? symbol, string? source = null, int limit = 500)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT cl.name AS client_name, o.client_id, o.symbol,
                   COALESCE(NULLIF(o.name,''), nm.nm) AS stock_name, o.side, o.price, o.volume,
                   o.status, o.order_time, o.fill_price, o.fill_volume, o.fee, o.origin, o.note
            FROM orders o LEFT JOIN clients cl ON cl.client_id=o.client_id
            LEFT JOIN (
              SELECT symbol, MAX(name) AS nm FROM (
                SELECT symbol, name FROM orders WHERE name IS NOT NULL AND name<>''
                UNION ALL SELECT symbol, name FROM signals WHERE name IS NOT NULL AND name<>''
                UNION ALL SELECT stock_code AS symbol, stock_name AS name FROM stock_picks WHERE stock_name IS NOT NULL AND stock_name<>''
              ) z GROUP BY symbol
            ) nm ON nm.symbol=o.symbol
            WHERE (@clientId IS NULL OR o.client_id=@clientId)
              AND (@fromMs IS NULL OR COALESCE(o.order_time,o.created_at) >= @fromMs)
              AND (@toMs IS NULL OR COALESCE(o.order_time,o.created_at) <= @toMs)
              AND (@symbol IS NULL OR o.symbol=@symbol)
              AND (@source IS NULL OR @source='all'
                   OR (@source='broker' AND o.origin='broker')
                   OR (@source='strategy' AND o.origin<>'broker'))
            ORDER BY COALESCE(o.order_time,o.created_at) DESC LIMIT @limit
            """, new { clientId, fromMs, toMs, symbol, source, limit })).AsList();
    }

    /// <summary>清空买卖记录。source: strategy=非broker / broker=券商 / all=全部；clientId 限定账户。返回删除条数。</summary>
    public async Task<int> ClearOrdersAsync(string? clientId, string? source)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteAsync("""
            DELETE FROM orders
            WHERE (@clientId IS NULL OR client_id=@clientId)
              AND (@source IS NULL OR @source='all'
                   OR (@source='broker' AND origin='broker')
                   OR (@source='strategy' AND origin<>'broker'))
            """, new { clientId, source });
    }

    /// <summary>全局净值序列：按 bar_time 汇总所有客户端 total_asset。</summary>
    public async Task<IReadOnlyList<dynamic>> GlobalEquitySeriesAsync()
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT bar_time, SUM(total_asset) AS total_asset, SUM(pnl_day) AS pnl_day, SUM(pnl_total) AS pnl_total
            FROM account_snapshots GROUP BY bar_time ORDER BY bar_time
            """)).AsList();
    }

    /// <summary>单客户收益数据：累计/当日盈亏 + 最大回撤(由净值序列算) + 成交笔数/手续费。</summary>
    public async Task<dynamic> StatsAsync(string clientId)
    {
        await using var c = await _f.OpenAsync();
        var latest = await c.QueryFirstOrDefaultAsync("""
            SELECT total_asset, pnl_day, pnl_total FROM account_snapshots
            WHERE client_id=@clientId ORDER BY bar_time DESC LIMIT 1
            """, new { clientId });
        var counts = await c.QueryFirstAsync("""
            SELECT COUNT(*) AS trade_count, COALESCE(SUM(fee),0) AS total_fee FROM orders WHERE client_id=@clientId
            """, new { clientId });
        var series = (await c.QueryAsync<decimal>("""
            SELECT total_asset FROM account_snapshots WHERE client_id=@clientId ORDER BY bar_time
            """, new { clientId })).ToList();
        decimal maxDd = 0, peak = 0;
        foreach (var v in series) { if (v > peak) peak = v; if (peak > 0) { var dd = (peak - v) / peak; if (dd > maxDd) maxDd = dd; } }

        var d = new Dictionary<string, object?>
        {
            ["total_asset"] = ((IDictionary<string, object>?)latest)?["total_asset"],
            ["pnl_total"] = ((IDictionary<string, object>?)latest)?["pnl_total"],
            ["pnl_day"] = ((IDictionary<string, object>?)latest)?["pnl_day"],
            ["max_drawdown"] = maxDd,
            ["trade_count"] = ((IDictionary<string, object>)counts)["trade_count"],
            ["total_fee"] = ((IDictionary<string, object>)counts)["total_fee"]
        };
        return d;
    }

    // ===== 报表引擎取数（clientId=null → 全局聚合所有客户端）=====

    /// <summary>报表用成交（全部时间）。全局=不限客户端。</summary>
    public async Task<IReadOnlyList<ReportOrderRow>> OrdersForReportAsync(string? clientId)
    {
        await using var c = await _f.OpenAsync();
        // Prefer-broker 改为「按方向」回退：券商真实成交(origin='broker')永远优先且权威；某一
        // 方向(买/卖)若有券商成交则该方向只用券商行(避免与策略侧 self/daily_t「下单意图」重复计买/卖腿)，
        // 但该方向若【没有】券商成交，则回退用策略侧成交行补腿。修复：账户只回报了买入券商成交、卖出
        // 券商成交缺失(信用账户卖出未被券商 DEAL 捕获)时，平仓卖腿仍能由策略侧成交补上 -> FIFO 产回合。
        return (await c.QueryAsync<ReportOrderRow>("""
            SELECT o.client_id, o.symbol, o.side, o.price, o.volume,
                   o.fill_price, o.fill_volume, o.fee, o.order_time, o.fill_time
            FROM orders o
            WHERE (@clientId IS NULL OR o.client_id=@clientId)
              AND o.side IN ('buy','sell')
              AND o.status NOT IN ('rejected','canceled','cancelled')
              AND (
                    o.origin = 'broker'
                 OR NOT EXISTS (
                        SELECT 1 FROM orders b
                        WHERE b.client_id = o.client_id
                          AND b.origin = 'broker'
                          AND b.side = o.side
                          AND b.status NOT IN ('rejected','canceled','cancelled'))
              )
            ORDER BY COALESCE(o.order_time, o.created_at)
            """, new { clientId })).AsList();
    }

    /// <summary>按日净值：每客户端取当日最后一条快照，再按日跨客户端汇总。clientId=null → 全局。</summary>
    public async Task<IReadOnlyList<ReportNavDay>> DailyNavAsync(string? clientId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<ReportNavDay>("""
            SELECT d AS day, SUM(total_asset) AS total_asset, SUM(pnl_day) AS pnl_day, SUM(pnl_total) AS pnl_total
            FROM (
              SELECT client_id,
                     DATE_FORMAT(FROM_UNIXTIME(bar_time/1000),'%Y-%m-%d') AS d,
                     total_asset, pnl_day, pnl_total,
                     ROW_NUMBER() OVER (PARTITION BY client_id, DATE(FROM_UNIXTIME(bar_time/1000))
                                        ORDER BY bar_time DESC) AS rn
              FROM account_snapshots
              WHERE (@clientId IS NULL OR client_id=@clientId)
            ) x
            WHERE x.rn=1
            GROUP BY d
            ORDER BY d
            """, new { clientId })).AsList();
    }

    /// <summary>持仓浮盈（按 symbol 汇总）。clientId=null → 全局合并所有客户端同 symbol。</summary>
    public async Task<IReadOnlyList<ReportPositionRow>> ReportPositionsAsync(string? clientId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<ReportPositionRow>("""
            SELECT symbol, MAX(name) AS name, SUM(pnl) AS pnl
            FROM positions
            WHERE (@clientId IS NULL OR client_id=@clientId)
            GROUP BY symbol
            """, new { clientId })).AsList();
    }

    /// <summary>代码→名称映射（来自 positions ∪ signals，覆盖已卖出/历史交易过的股票）。clientId=null → 全局。</summary>
    public async Task<IReadOnlyDictionary<string, string>> SymbolNamesAsync(string? clientId)
    {
        await using var c = await _f.OpenAsync();
        var rows = await c.QueryAsync("""
            SELECT symbol, MAX(name) AS name FROM (
              SELECT symbol, name FROM positions WHERE (@clientId IS NULL OR client_id=@clientId)
              UNION ALL
              SELECT symbol, name FROM signals WHERE (@clientId IS NULL OR client_id=@clientId)
            ) t WHERE name IS NOT NULL AND name<>'' GROUP BY symbol
            """, new { clientId });
        var d = new Dictionary<string, string>();
        foreach (var r in rows)
        {
            var dict = (IDictionary<string, object>)r;
            var sym = dict["symbol"] as string;
            var nm = dict["name"] as string;
            if (!string.IsNullOrEmpty(sym) && !string.IsNullOrEmpty(nm)) d[sym] = nm!;
        }
        return d;
    }

    /// <summary>当前持仓明细（含客户名，逐行）。clientId=null → 全局所有客户端持仓。供首页/报表「持仓明细」用。</summary>
    public async Task<IReadOnlyList<dynamic>> PositionsDetailAsync(string? clientId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT cl.name AS client_name, p.client_id, p.symbol, p.name, p.volume, p.can_use_volume,
                   p.avg_cost, p.price, p.market_value, p.pnl, p.pnl_pct, p.day_pnl,
                   -- 系统买入判定（权威=策略真实下单/回合所有权）：本回合该股有过策略下单
                   -- (strategy_rounds active=1，订单编号已记录) → 系统在交易它，默认按风控/股票池
                   -- 自动止损，无需人工授权。其次=客户端上报的 system_managed(owned/策略重放持有)。
                   -- 二者皆否 = 人工买入 → 接管止损可改。
                   -- 【已移除】旧的「有过 entry 信号」兜底——信号≠真下单，会把策略仅分析过(出过
                   -- entry 信号但从未真买)的人工持仓误判成系统(如京东方)，正是本次要修的 bug。
                   (p.system_managed = 1
                     OR EXISTS(SELECT 1 FROM strategy_rounds r
                               WHERE r.client_id=p.client_id AND r.symbol=p.symbol AND r.active=1)) AS system_managed
            FROM positions p LEFT JOIN clients cl ON cl.client_id=p.client_id
            WHERE (@clientId IS NULL OR p.client_id=@clientId)
            ORDER BY p.market_value DESC
            """, new { clientId })).AsList();
    }

    /// <summary>该客户端当前有 active 策略回合的股票代码（=本回合策略下单/持有的票）。下发给客户端
    /// 合并进 _owned，使其对这些票默认自动止损（即使有限窗口策略重放显示空仓）。</summary>
    public async Task<IReadOnlyList<string>> ActiveRoundSymbolsAsync(string clientId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<string>("""
            SELECT DISTINCT symbol FROM strategy_rounds WHERE client_id=@clientId AND active=1
            """, new { clientId })).AsList();
    }

    /// <summary>账户汇总（每账户：持仓总市值 + 账户净值 + 累计/当日盈亏 + 持仓浮盈）。供持仓明细「按账户汇总 + 总汇总」。</summary>
    public async Task<IReadOnlyList<AccountSummaryDto>> AccountSummaryAsync(string? clientId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<AccountSummaryDto>("""
            SELECT cl.client_id, cl.name AS client_name,
                   COALESCE(a.total_asset,0) AS net_value,
                   COALESCE(a.available,0)   AS available,
                   COALESCE(a.buy_power,0)   AS buy_power,
                   COALESCE(a.pnl_total,0)   AS pnl_total,
                   COALESCE(a.pnl_day,0)     AS pnl_day,
                   COALESCE(pm.market_value,0) AS market_value,
                   COALESCE(pm.pos_pnl,0)      AS pos_pnl
            FROM clients cl
            LEFT JOIN account_snapshots a ON a.id=
                 (SELECT id FROM account_snapshots WHERE client_id=cl.client_id ORDER BY bar_time DESC, id DESC LIMIT 1)
            LEFT JOIN (SELECT client_id, SUM(market_value) AS market_value, SUM(pnl) AS pos_pnl
                       FROM positions GROUP BY client_id) pm ON pm.client_id=cl.client_id
            WHERE (@clientId IS NULL OR cl.client_id=@clientId)
            ORDER BY net_value DESC
            """, new { clientId })).AsList();
    }

    // ---------- 跟单：分析源(数据最新的在线客户端) + 其可执行信号 ----------

    /// <summary>数据最新的在线客户端(按其最近一次大盘 000001.SH 信号 bar_time)。用作「分析源/主脑」。
    /// exclude=调用者自身(数据不足的跟单端不能选自己)；null=不排除。无则返回 null。</summary>
    public async Task<string?> FreshestMarketClientAsync(string? exclude, long nowMs, long timeoutMs)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<string?>("""
            SELECT s.client_id
            FROM signals s
            JOIN clients c ON c.client_id = s.client_id
            WHERE s.symbol='000001.SH'
              AND (@exclude IS NULL OR s.client_id <> @exclude)
              AND c.last_seen IS NOT NULL AND (@nowMs - c.last_seen) <= @timeoutMs
            GROUP BY s.client_id
            ORDER BY MAX(s.bar_time) DESC
            LIMIT 1
            """, new { exclude, nowMs, timeoutMs });
    }

    public sealed class FollowSig
    {
        public string Symbol { get; set; } = "";
        public string? Name { get; set; }
        public string Side { get; set; } = "";       // buy / sell
        public string Action { get; set; } = "";      // entry/add/stop_loss/close
        public decimal? Entry { get; set; }           // 信号价（限价/追价基准）
        public decimal? Sl { get; set; }              // 止损（跟单端本地按此风控定量）
        public string? Reason { get; set; }
        public long BarTime { get; set; }
    }

    /// <summary>分析源「最新一根 bar」的可执行信号：未被闸门拦截的买入(entry/add) + 卖出/止损(stop_loss/close)。
    /// 跟单端据此在自己账户下单（本地按余额/风控定量）。trail_stop(仅移动止损位、非卖出)不含。</summary>
    public async Task<IReadOnlyList<FollowSig>> SourceFollowSignalsAsync(string sourceClientId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<FollowSig>("""
            SELECT symbol AS Symbol, name AS Name, side AS Side, action AS Action,
                   entry AS Entry, sl AS Sl, reason AS Reason, bar_time AS BarTime
            FROM signals
            WHERE client_id=@src
              AND action IN ('entry','add','stop_loss','close')
              AND bar_time = (SELECT MAX(bar_time) FROM signals
                              WHERE client_id=@src AND action IN ('entry','add','stop_loss','close'))
              AND ( action IN ('stop_loss','close')                       -- 卖出/止损全取
                    OR (blocked_reason IS NULL OR blocked_reason='') )    -- 买入仅取未被拦截的
            """, new { src = sourceClientId })).AsList();
    }
}
