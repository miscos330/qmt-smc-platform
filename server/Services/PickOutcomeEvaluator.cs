using Dapper;
using XbyFund.Core.Contracts;

namespace XbyFund.Data.Services;

/// <summary>
/// 选股历史 T+5 / T+10 / T+20 公开验真账本计算器（借鉴 AlphaSift track-record 与 DSA DecisionSignalOutcome）：
/// - 严格按发现日后首个交易日开盘价（next_open）作为基准买入价，无未来函数；
/// - 自动识别开盘一字涨停（untradable_limit_up），避免把买不进的一字板算成虚高收益；
/// - 计算绝对收益、相对沪深 300 基准超额收益、路径最大浮盈（MFE）与路径最大回撤（MAE）；
/// - 按来源分组汇总（AI 选股 vs 纯规则入池）供看板与只读 MCP 查询。
/// </summary>
public sealed class PickOutcomeEvaluator
{
    public sealed record PickOutcomeDto(
        string DiscoveryDate,
        string StockCode,
        string StockName,
        string Model,
        string Source,
        string? AnchorDate,
        double? EntryOpen,
        string? UntradableReason,
        double? RetT5,
        double? ExcessT5,
        double? RetT10,
        double? ExcessT10,
        double? RetT20,
        double? ExcessT20,
        double? MfePct,
        double? MaePct);

    public sealed record CohortSummaryDto(
        string Cohort,
        int TotalPicks,
        int TradablePicks,
        int UntradableLimitUp,
        double? AvgRetT5,
        double? AvgExcessT5,
        double? WinRateT5,
        double? AvgRetT10,
        double? AvgExcessT10,
        double? AvgRetT20,
        double? AvgExcessT20);

    private static readonly TimeZoneInfo ChinaTz = ResolveChinaTimeZone();

    /// <summary>纯函数评估单次选股记录的 T+5/10/20 表现与路径指标。</summary>
    public static PickOutcomeDto EvaluateSingle(
        string discoveryDate,
        string stockCode,
        string stockName,
        string model,
        string source,
        IReadOnlyList<OhlcvBarDto> dailyBars,
        IReadOnlyList<OhlcvBarDto>? benchmarkDailyBars = null,
        bool isSt = false)
    {
        if (!DateOnly.TryParse(discoveryDate, out var discDay) || dailyBars.Count == 0)
        {
            return new PickOutcomeDto(discoveryDate, stockCode, stockName, model, source,
                null, null, "insufficient_bars", null, null, null, null, null, null, null, null);
        }

        var ordered = dailyBars
            .Where(b => b.Timestamp > 0 && b.Open > 0 && b.Close > 0)
            .OrderBy(b => b.Timestamp)
            .ToList();
        var days = ordered.Select(b => ToChinaDate(b.Timestamp)).ToList();

        // Anchor bar = first trading bar strictly AFTER discoveryDate (next_open)
        int anchorIdx = -1;
        for (int i = 0; i < days.Count; i++)
        {
            if (days[i] > discDay)
            {
                anchorIdx = i;
                break;
            }
        }
        if (anchorIdx < 0)
        {
            return new PickOutcomeDto(discoveryDate, stockCode, stockName, model, source,
                null, null, "pending_next_session", null, null, null, null, null, null, null, null);
        }

        var anchor = ordered[anchorIdx];
        var anchorDate = days[anchorIdx];
        double entryOpen = anchor.Open;

        // Check one-tick limit-up at open (untradable)
        if (anchorIdx > 0)
        {
            double prevClose = ordered[anchorIdx - 1].Close;
            double limPct = LimitPctOf(stockCode, isSt);
            double limitUp = Math.Round(prevClose * (1.0 + limPct), 2);
            double eps = Math.Max(0.005, limitUp * 0.0005);
            if (anchor.Low >= limitUp - eps && Math.Abs(anchor.High - anchor.Low) <= eps * 2.0)
            {
                return new PickOutcomeDto(discoveryDate, stockCode, stockName, model, source,
                    anchorDate.ToString("yyyy-MM-dd"), Math.Round(entryOpen, 4), "untradable_limit_up",
                    null, null, null, null, null, null, null, null);
            }
        }

        var benchByDate = new Dictionary<DateOnly, OhlcvBarDto>();
        if (benchmarkDailyBars is not null)
        {
            foreach (var bb in benchmarkDailyBars)
                benchByDate[ToChinaDate(bb.Timestamp)] = bb;
        }
        double? benchAnchorOpen = benchByDate.TryGetValue(anchorDate, out var ba) && ba.Open > 0 ? ba.Open : null;

        (double? ret, double? excess) CalcHorizon(int horizon)
        {
            // T+horizon trading session relative to anchor (anchor is T+1; T+5 is anchorIdx + 4)
            int targetIdx = anchorIdx + Math.Max(1, horizon) - 1;
            if (targetIdx >= ordered.Count) return (null, null);
            var tb = ordered[targetIdx];
            double raw = (tb.Close - entryOpen) / entryOpen * 100.0;
            double? ex = null;
            if (benchAnchorOpen is > 0 && benchByDate.TryGetValue(days[targetIdx], out var bt) && bt.Close > 0)
            {
                double bRet = (bt.Close - benchAnchorOpen.Value) / benchAnchorOpen.Value * 100.0;
                ex = Math.Round(raw - bRet, 2);
            }
            return (Math.Round(raw, 2), ex);
        }

        var (r5, e5) = CalcHorizon(5);
        var (r10, e10) = CalcHorizon(10);
        var (r20, e20) = CalcHorizon(20);

        // Path MFE / MAE across up to 20 trading sessions from anchor
        int pathEnd = Math.Min(ordered.Count - 1, anchorIdx + 19);
        double maxH = ordered[anchorIdx].High;
        double minL = ordered[anchorIdx].Low;
        for (int k = anchorIdx; k <= pathEnd; k++)
        {
            if (ordered[k].High > maxH) maxH = ordered[k].High;
            if (ordered[k].Low < minL) minL = ordered[k].Low;
        }
        double mfe = Math.Round((maxH - entryOpen) / entryOpen * 100.0, 2);
        double mae = Math.Round((minL - entryOpen) / entryOpen * 100.0, 2);

        return new PickOutcomeDto(
            discoveryDate,
            stockCode,
            stockName,
            model,
            source,
            anchorDate.ToString("yyyy-MM-dd"),
            Math.Round(entryOpen, 4),
            null,
            r5, e5, r10, e10, r20, e20,
            mfe, mae);
    }

    /// <summary>按 cohort（all / ai / rule）汇总 T+5/10/20 平均收益、超额收益与胜率。</summary>
    public static List<CohortSummaryDto> Summarize(IReadOnlyList<PickOutcomeDto> outcomes)
    {
        var list = new List<CohortSummaryDto>();
        void AddCohort(string name, IEnumerable<PickOutcomeDto> rows)
        {
            var all = rows.ToList();
            if (all.Count == 0) return;
            var tradable = all.Where(x => string.IsNullOrEmpty(x.UntradableReason)).ToList();
            int limUp = all.Count(x => x.UntradableReason == "untradable_limit_up");

            double? Avg(IEnumerable<double?> vals)
            {
                var v = vals.Where(x => x.HasValue).Select(x => x!.Value).ToList();
                return v.Count > 0 ? Math.Round(v.Average(), 2) : null;
            }
            var t5Vals = tradable.Where(x => x.RetT5.HasValue).Select(x => x.RetT5!.Value).ToList();
            double? win5 = t5Vals.Count > 0 ? Math.Round(t5Vals.Count(v => v > 0) * 100.0 / t5Vals.Count, 2) : null;

            list.Add(new CohortSummaryDto(
                name,
                all.Count,
                tradable.Count,
                limUp,
                Avg(tradable.Select(x => x.RetT5)),
                Avg(tradable.Select(x => x.ExcessT5)),
                win5,
                Avg(tradable.Select(x => x.RetT10)),
                Avg(tradable.Select(x => x.ExcessT10)),
                Avg(tradable.Select(x => x.RetT20)),
                Avg(tradable.Select(x => x.ExcessT20))));
        }

        AddCohort("all", outcomes);
        foreach (var grp in outcomes.GroupBy(x => string.IsNullOrWhiteSpace(x.Source) ? "ai" : x.Source, StringComparer.OrdinalIgnoreCase))
            AddCohort(grp.Key, grp);

        return list;
    }

    public static double LimitPctOf(string symbol, bool isSt = false)
    {
        if (isSt) return 0.05;
        var clean = (symbol ?? "").Trim().ToUpperInvariant().Split('.')[0];
        if (clean.StartsWith("688") || clean.StartsWith("689") || clean.StartsWith("300") || clean.StartsWith("301"))
            return 0.20;
        if (clean.StartsWith("8") || clean.StartsWith("4") || clean.StartsWith("920") || (symbol ?? "").EndsWith(".BJ", StringComparison.OrdinalIgnoreCase))
            return 0.30;
        return 0.10;
    }

    private readonly MySqlConnectionFactory _db;
    private readonly MarketBarsService _bars;

    public PickOutcomeEvaluator(MySqlConnectionFactory db, MarketBarsService bars)
    {
        _db = db;
        _bars = bars;
    }

    public async Task<(List<PickOutcomeDto> Items, List<CohortSummaryDto> Cohorts)> EvaluateRecentAsync(
        int limit = 100,
        bool refresh = false,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 500);
        await using var conn = await _db.OpenAsync(ct);

        if (refresh)
        {
            var picks = (await conn.QueryAsync("""
                SELECT discovery_date, stock_code, stock_name, model
                FROM stock_picks
                ORDER BY discovery_date DESC, id ASC
                LIMIT @limit
                """, new { limit })).AsList();

            var benchPayload = await _bars.GetBarsAsync("000300.SH", "1d", 250, null, force: false, ct);
            var benchBars = benchPayload.Bars;
            var cacheBars = new Dictionary<string, List<OhlcvBarDto>>(StringComparer.OrdinalIgnoreCase);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            foreach (var r in picks)
            {
                var d = (IDictionary<string, object?>)r;
                var discDate = d["discovery_date"]?.ToString() ?? "";
                var code = MarketBarsService.NormalizeSymbol(d["stock_code"]?.ToString() ?? "");
                var name = d["stock_name"]?.ToString() ?? "";
                var model = d["model"]?.ToString() ?? "";
                if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(discDate)) continue;

                if (!cacheBars.TryGetValue(code, out var sBars))
                {
                    var p = await _bars.GetBarsAsync(code, "1d", 250, null, force: false, ct);
                    sBars = p.Bars;
                    cacheBars[code] = sBars;
                }

                string src = string.IsNullOrWhiteSpace(model) || model.Equals("rule", StringComparison.OrdinalIgnoreCase) ? "rule" : "ai";
                var ev = EvaluateSingle(discDate, code, name, model, src, sBars, benchBars, isSt: name.Contains("ST", StringComparison.OrdinalIgnoreCase));
                await conn.ExecuteAsync("""
                    INSERT INTO stock_pick_outcomes
                      (discovery_date, stock_code, stock_name, model, source, anchor_date, entry_open, untradable_reason,
                       ret_t5, excess_t5, ret_t10, excess_t10, ret_t20, excess_t20, mfe_pct, mae_pct, evaluated_at)
                    VALUES
                      (@DiscoveryDate, @StockCode, @StockName, @Model, @Source, @AnchorDate, @EntryOpen, @UntradableReason,
                       @RetT5, @ExcessT5, @RetT10, @ExcessT10, @RetT20, @ExcessT20, @MfePct, @MaePct, @nowMs)
                    ON DUPLICATE KEY UPDATE
                      stock_name=VALUES(stock_name), model=VALUES(model), source=VALUES(source),
                      anchor_date=VALUES(anchor_date), entry_open=VALUES(entry_open), untradable_reason=VALUES(untradable_reason),
                      ret_t5=VALUES(ret_t5), excess_t5=VALUES(excess_t5), ret_t10=VALUES(ret_t10), excess_t10=VALUES(excess_t10),
                      ret_t20=VALUES(ret_t20), excess_t20=VALUES(excess_t20), mfe_pct=VALUES(mfe_pct), mae_pct=VALUES(mae_pct),
                      evaluated_at=VALUES(evaluated_at)
                    """, new
                {
                    ev.DiscoveryDate, ev.StockCode, ev.StockName, ev.Model, ev.Source, ev.AnchorDate, ev.EntryOpen, ev.UntradableReason,
                    ev.RetT5, ev.ExcessT5, ev.RetT10, ev.ExcessT10, ev.RetT20, ev.ExcessT20, ev.MfePct, ev.MaePct, nowMs
                });
            }
        }

        var rows = (await conn.QueryAsync("""
            SELECT discovery_date, stock_code, stock_name, model, source, anchor_date, entry_open, untradable_reason,
                   ret_t5, excess_t5, ret_t10, excess_t10, ret_t20, excess_t20, mfe_pct, mae_pct
            FROM stock_pick_outcomes
            ORDER BY discovery_date DESC, id ASC
            LIMIT @limit
            """, new { limit })).AsList();

        var items = new List<PickOutcomeDto>(rows.Count);
        foreach (var r in rows)
        {
            var d = (IDictionary<string, object?>)r;
            double? Dbl(string k) => d.TryGetValue(k, out var v) && v is not null ? Convert.ToDouble(v) : null;
            items.Add(new PickOutcomeDto(
                d["discovery_date"]?.ToString() ?? "",
                d["stock_code"]?.ToString() ?? "",
                d["stock_name"]?.ToString() ?? "",
                d["model"]?.ToString() ?? "",
                d["source"]?.ToString() ?? "ai",
                d["anchor_date"]?.ToString(),
                Dbl("entry_open"),
                d["untradable_reason"]?.ToString(),
                Dbl("ret_t5"), Dbl("excess_t5"),
                Dbl("ret_t10"), Dbl("excess_t10"),
                Dbl("ret_t20"), Dbl("excess_t20"),
                Dbl("mfe_pct"), Dbl("mae_pct")));
        }

        return (items, Summarize(items));
    }

    private static DateOnly ToChinaDate(long unixMs)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
            DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime, ChinaTz));

    private static TimeZoneInfo ResolveChinaTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("China Standard Time"); }
        catch { return TimeZoneInfo.CreateCustomTimeZone("CST", TimeSpan.FromHours(8), "CST", "CST"); }
    }
}
