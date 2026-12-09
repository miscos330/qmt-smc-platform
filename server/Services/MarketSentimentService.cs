using System.IO;
using System.Net.Http;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.Logging;

namespace XbyFund.Data.Services;

/// <summary>
/// A 股短线市场情绪快照与温度计服务（借鉴 DSA market_sentiment 完整度审计 + 短线涨跌停溢价维度）：
/// - 计算涨停家数、跌停家数、炸板率、最高连板高度、昨涨停今日平均溢价、综合情绪分(0~100)与区间状态(ice/weak/neutral/warm/euphoric)；
/// - 显式输出 quality_status (complete/partial)、completeness 与 provider_trace，便于看板与只读 MCP 透明审计；
/// - 仅做只读监测与建议仓位系数，绝不擅自修改实盘风控开关。
/// </summary>
public sealed class MarketSentimentService
{
    public sealed record SentimentSnapshotDto(
        string TradeDate,
        string DefinitionVersion,
        string QualityStatus,          // complete | partial
        int LimitUpCount,
        int LimitDownCount,
        int BrokenLimitUpCount,
        double BrokenRatePct,
        int MaxConsecBoards,
        double? PrevLimitUpPremiumPct,
        double? TotalTurnoverYi,
        double SentimentScore,
        string Regime,                 // ice | weak | neutral | warm | euphoric
        double AdvisorySizeFactor,     // 0.50 .. 1.00 (advisory only)
        Dictionary<string, bool> Completeness,
        Dictionary<string, string> ProviderTrace,
        long CreatedAt);

    private static readonly HttpClient PublicHttp = CreateHttpClient();
    private readonly MySqlConnectionFactory? _db;
    private readonly ILogger<MarketSentimentService>? _log;

    public MarketSentimentService(MySqlConnectionFactory? db = null, ILogger<MarketSentimentService>? log = null)
    {
        _db = db;
        _log = log;
    }

    private static HttpClient CreateHttpClient()
    {
        var h = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };
        var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(8) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) QmtSmcPlatform/2.1");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://quote.eastmoney.com/");
        return c;
    }

    /// <summary>纯函数情绪评分器（可完全离线单元测试）。</summary>
    public static SentimentSnapshotDto ComputeSnapshot(
        string tradeDate,
        int limitUpCount,
        int limitDownCount,
        int brokenLimitUpCount,
        int maxConsecBoards,
        double? prevLimitUpPremiumPct,
        double? totalTurnoverYi,
        Dictionary<string, bool>? completeness = null,
        Dictionary<string, string>? providerTrace = null,
        long? nowMs = null)
    {
        limitUpCount = Math.Max(0, limitUpCount);
        limitDownCount = Math.Max(0, limitDownCount);
        brokenLimitUpCount = Math.Max(0, brokenLimitUpCount);
        maxConsecBoards = Math.Max(0, maxConsecBoards);

        int attempts = limitUpCount + brokenLimitUpCount;
        double brokenRate = attempts > 0 ? Math.Round(brokenLimitUpCount * 100.0 / attempts, 2) : 0.0;

        // Weighted 0..100 score anchored around 50
        double score = 50.0;
        // 1) Limit-up vs limit-down breadth (-25 .. +25)
        double breadthRatio = (limitUpCount + limitDownCount) > 0
            ? (double)(limitUpCount - limitDownCount) / (limitUpCount + limitDownCount)
            : 0.0;
        score += breadthRatio * 22.0;
        score += Math.Clamp((limitUpCount - 40) * 0.15, -8.0, 10.0);

        // 2) Broken-board penalty (healthy <= 25%, bad >= 45%)
        score -= Math.Clamp((brokenRate - 25.0) * 0.4, -5.0, 15.0);

        // 3) Consecutive-board height bonus
        score += Math.Clamp((maxConsecBoards - 3) * 2.5, -6.0, 10.0);

        // 4) Yesterday's limit-up premium (-12 .. +12)
        if (prevLimitUpPremiumPct.HasValue && double.IsFinite(prevLimitUpPremiumPct.Value))
            score += Math.Clamp(prevLimitUpPremiumPct.Value * 2.5, -12.0, 12.0);

        score = Math.Round(Math.Clamp(score, 0.0, 100.0), 2);
        string regime = score < 25.0 ? "ice"
                      : score < 42.0 ? "weak"
                      : score < 65.0 ? "neutral"
                      : score < 82.0 ? "warm"
                      : "euphoric";
        double sizeFactor = regime switch
        {
            "ice" => 0.50,
            "weak" => 0.75,
            "euphoric" => 0.85, // avoid blind peak chasing
            _ => 1.00
        };

        var comp = completeness ?? new Dictionary<string, bool>
        {
            ["limit_up"] = true,
            ["limit_down"] = true,
            ["broken"] = true,
            ["prev_premium"] = prevLimitUpPremiumPct.HasValue,
        };
        bool allComplete = comp.TryGetValue("limit_up", out var a) && a
                        && comp.TryGetValue("limit_down", out var b) && b
                        && comp.TryGetValue("broken", out var c) && c;
        string quality = allComplete ? "complete" : "partial";

        return new SentimentSnapshotDto(
            tradeDate,
            "v1",
            quality,
            limitUpCount,
            limitDownCount,
            brokenLimitUpCount,
            brokenRate,
            maxConsecBoards,
            prevLimitUpPremiumPct.HasValue ? Math.Round(prevLimitUpPremiumPct.Value, 2) : null,
            totalTurnoverYi.HasValue ? Math.Round(totalTurnoverYi.Value, 2) : null,
            score,
            regime,
            sizeFactor,
            comp,
            providerTrace ?? new Dictionary<string, string>(),
            nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>采集当日（或指定 yyyyMMdd）A 股涨跌停池情绪快照并落库（外网失败自动降级返回 partial）。</summary>
    public async Task<SentimentSnapshotDto> CaptureAndSaveAsync(string? tradeDate = null, CancellationToken ct = default)
    {
        var day = string.IsNullOrWhiteSpace(tradeDate) ? DateTime.Now.ToString("yyyy-MM-dd") : tradeDate.Trim();
        var ymd = day.Replace("-", "");
        var completeness = new Dictionary<string, bool>();
        var trace = new Dictionary<string, string>();

        int limitUp = 0, maxBoards = 0, limitDown = 0, broken = 0;
        double? prevPremium = null;

        // 1) Limit-up pool
        var zt = await FetchPoolAsync($"https://push2ex.eastmoney.com/getTopicZTPool?ut=7eea3edcaed734bea9cbfc24409ed989&dpt=wz.ztzt&Pageindex=0&pagesize=500&sort=fbt:asc&date={ymd}", ct);
        if (zt.Ok)
        {
            limitUp = zt.Total;
            maxBoards = zt.MaxBoards;
            completeness["limit_up"] = true;
            trace["limit_up"] = "eastmoney_zt_pool";
        }
        else
        {
            completeness["limit_up"] = false;
            trace["limit_up"] = zt.Error ?? "failed";
        }

        // 2) Limit-down pool
        var dt = await FetchPoolAsync($"https://push2ex.eastmoney.com/getTopicDTPool?ut=7eea3edcaed734bea9cbfc24409ed989&dpt=wz.ztzt&Pageindex=0&pagesize=500&sort=fund:asc&date={ymd}", ct);
        completeness["limit_down"] = dt.Ok;
        trace["limit_down"] = dt.Ok ? "eastmoney_dt_pool" : (dt.Error ?? "failed");
        if (dt.Ok) limitDown = dt.Total;

        // 3) Broken limit-up pool (炸板池)
        var zb = await FetchPoolAsync($"https://push2ex.eastmoney.com/getTopicZBPool?ut=7eea3edcaed734bea9cbfc24409ed989&dpt=wz.ztzt&Pageindex=0&pagesize=500&sort=fbt:asc&date={ymd}", ct);
        completeness["broken"] = zb.Ok;
        trace["broken"] = zb.Ok ? "eastmoney_zb_pool" : (zb.Error ?? "failed");
        if (zb.Ok) broken = zb.Total;

        // 4) Yesterday's limit-up today's average return (昨涨停溢价)
        var prev = await FetchPoolAsync($"https://push2ex.eastmoney.com/getTopicQSPool?ut=7eea3edcaed734bea9cbfc24409ed989&dpt=wz.ztzt&Pageindex=0&pagesize=500&sort=zdp:desc&date={ymd}", ct);
        completeness["prev_premium"] = prev.Ok && prev.AvgZdp.HasValue;
        trace["prev_premium"] = prev.Ok ? "eastmoney_qs_pool" : (prev.Error ?? "failed");
        if (prev.Ok) prevPremium = prev.AvgZdp;

        var snap = ComputeSnapshot(day, limitUp, limitDown, broken, maxBoards, prevPremium, null, completeness, trace);

        if (_db is not null)
        {
            try
            {
                await using var conn = await _db.OpenAsync(ct);
                await conn.ExecuteAsync("""
                    INSERT INTO market_sentiment_snapshots
                      (trade_date, definition_version, quality_status, limit_up_count, limit_down_count,
                       broken_limit_up_count, broken_rate_pct, max_consec_boards, prev_limit_up_premium_pct,
                       total_turnover_yi, sentiment_score, regime, provider_trace_json, completeness_json, created_at)
                    VALUES
                      (@TradeDate, @DefinitionVersion, @QualityStatus, @LimitUpCount, @LimitDownCount,
                       @BrokenLimitUpCount, @BrokenRatePct, @MaxConsecBoards, @PrevLimitUpPremiumPct,
                       @TotalTurnoverYi, @SentimentScore, @Regime, @traceJson, @compJson, @CreatedAt)
                    ON DUPLICATE KEY UPDATE
                      quality_status=VALUES(quality_status), limit_up_count=VALUES(limit_up_count),
                      limit_down_count=VALUES(limit_down_count), broken_limit_up_count=VALUES(broken_limit_up_count),
                      broken_rate_pct=VALUES(broken_rate_pct), max_consec_boards=VALUES(max_consec_boards),
                      prev_limit_up_premium_pct=VALUES(prev_limit_up_premium_pct), total_turnover_yi=VALUES(total_turnover_yi),
                      sentiment_score=VALUES(sentiment_score), regime=VALUES(regime),
                      provider_trace_json=VALUES(provider_trace_json), completeness_json=VALUES(completeness_json),
                      created_at=VALUES(created_at)
                    """, new
                {
                    snap.TradeDate, snap.DefinitionVersion, snap.QualityStatus, snap.LimitUpCount, snap.LimitDownCount,
                    snap.BrokenLimitUpCount, snap.BrokenRatePct, snap.MaxConsecBoards, snap.PrevLimitUpPremiumPct,
                    snap.TotalTurnoverYi, snap.SentimentScore, snap.Regime,
                    traceJson = JsonSerializer.Serialize(snap.ProviderTrace),
                    compJson = JsonSerializer.Serialize(snap.Completeness),
                    snap.CreatedAt
                });
            }
            catch (Exception ex)
            {
                _log?.LogWarning(ex, "[sentiment] persist failed for {Day}", day);
            }
        }
        return snap;
    }

    public async Task<List<SentimentSnapshotDto>> GetRecentAsync(int days = 30, CancellationToken ct = default)
    {
        var outList = new List<SentimentSnapshotDto>();
        if (_db is null) return outList;
        days = Math.Clamp(days, 1, 180);
        await using var conn = await _db.OpenAsync(ct);
        var rows = (await conn.QueryAsync("""
            SELECT trade_date, definition_version, quality_status, limit_up_count, limit_down_count,
                   broken_limit_up_count, broken_rate_pct, max_consec_boards, prev_limit_up_premium_pct,
                   total_turnover_yi, sentiment_score, regime, provider_trace_json, completeness_json, created_at
            FROM market_sentiment_snapshots
            ORDER BY trade_date DESC
            LIMIT @days
            """, new { days })).AsList();

        foreach (var r in rows)
        {
            var d = (IDictionary<string, object?>)r;
            double? Dbl(string k) => d.TryGetValue(k, out var v) && v is not null ? Convert.ToDouble(v) : null;
            var trace = TryParseDict<string>(d["provider_trace_json"]?.ToString());
            var comp = TryParseDict<bool>(d["completeness_json"]?.ToString());
            var regime = d["regime"]?.ToString() ?? "neutral";
            double sf = regime switch { "ice" => 0.50, "weak" => 0.75, "euphoric" => 0.85, _ => 1.00 };
            outList.Add(new SentimentSnapshotDto(
                d["trade_date"]?.ToString() ?? "",
                d["definition_version"]?.ToString() ?? "v1",
                d["quality_status"]?.ToString() ?? "partial",
                Convert.ToInt32(d["limit_up_count"] ?? 0),
                Convert.ToInt32(d["limit_down_count"] ?? 0),
                Convert.ToInt32(d["broken_limit_up_count"] ?? 0),
                Convert.ToDouble(d["broken_rate_pct"] ?? 0.0),
                Convert.ToInt32(d["max_consec_boards"] ?? 0),
                Dbl("prev_limit_up_premium_pct"),
                Dbl("total_turnover_yi"),
                Convert.ToDouble(d["sentiment_score"] ?? 50.0),
                regime,
                sf,
                comp,
                trace,
                Convert.ToInt64(d["created_at"] ?? 0L)));
        }
        return outList;
    }

    internal sealed record PoolFetchResult(bool Ok, int Total, int MaxBoards, double? AvgZdp, string? Error);

    private async Task<PoolFetchResult> FetchPoolAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await PublicHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return new(false, 0, 0, null, $"HTTP {(int)resp.StatusCode}");
            var bytes = await ReadBoundedAsync(resp.Content, 2 * 1024 * 1024, ct);
            return ParseEastmoneyPool(bytes);
        }
        catch (Exception ex)
        {
            _log?.LogDebug(ex, "[sentiment] fetch error");
            return new(false, 0, 0, null, ex.Message);
        }
    }

    internal static PoolFetchResult ParseEastmoneyPool(byte[] jsonBytes)
    {
        using var doc = JsonDocument.Parse(jsonBytes);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return new(false, 0, 0, null, "empty_data");
        int tc = data.TryGetProperty("tc", out var tcEl) && tcEl.TryGetInt32(out var n) ? n : 0;
        int maxB = 0;
        double sumZdp = 0;
        int cntZdp = 0;
        if (data.TryGetProperty("pool", out var pool) && pool.ValueKind == JsonValueKind.Array)
        {
            if (tc == 0) tc = pool.GetArrayLength();
            foreach (var row in pool.EnumerateArray())
            {
                if (row.TryGetProperty("lbc", out var lbc) && lbc.TryGetInt32(out var b) && b > maxB)
                    maxB = b;
                if (row.TryGetProperty("zdp", out var zdp) && zdp.TryGetDouble(out var pct) && double.IsFinite(pct))
                {
                    sumZdp += pct;
                    cntZdp++;
                }
            }
        }
        return new(true, tc, maxB, cntZdp > 0 ? sumZdp / cntZdp : null, null);
    }

    private static Dictionary<string, T> TryParseDict<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, T>>(json) ?? new(); }
        catch { return new(); }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int total = 0;
        while (true)
        {
            int n = await stream.ReadAsync(buf, ct);
            if (n <= 0) break;
            total += n;
            if (total > maxBytes) throw new InvalidOperationException("response_too_large");
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }
}
