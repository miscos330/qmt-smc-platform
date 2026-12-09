using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using XbyFund.Core.Contracts;
using XbyFund.Core.Options;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

/// <summary>
/// 多源高可用 K 线与 SMC/ICT 结构服务：
/// 1. 主源：向在线 QMT 客户端下发 fetch_bars 指令，直接取实盘同源 md_ex K 线与 Python IctOB/IctFVG/Liquidity/BOS 结构；
/// 2. 兜底降级链：客户端离线或超时时，若 EnablePublicMarketFallback=true，按 东方财富 → 腾讯 → 新浪 顺序自动降级，
///    每源带连续失败熔断冷却（3 次连续失败冷却 120s），并透传 source 与 quality_status 便于审计；
/// 3. 绝不伪造行情：全部源不可用时诚实返回 source="unavailable" 与空数组。
/// </summary>
public sealed class MarketBarsService
{
    private sealed class ProviderBreaker
    {
        public int FailStreak;
        public long OpenUntilMs;
    }

    private static readonly HttpClient PublicHttp = CreateHttpClient();
    private static readonly HashSet<string> AllowedPeriods = new(StringComparer.OrdinalIgnoreCase)
    {
        "1d", "60m", "15m", "1m", "timeline"
    };

    private static readonly TimeZoneInfo ChinaTz = ResolveChinaTimeZone();

    private readonly IMemoryCache _cache;
    private readonly ReadRepository _read;
    private readonly CommandRepository _commands;
    private readonly ServerOptions _opt;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ClientBarsReport>> _pending = new();
    private readonly ConcurrentDictionary<string, ProviderBreaker> _breakers = new(StringComparer.OrdinalIgnoreCase);

    private bool IsCircuitOpen(string provider, long nowMs)
        => _breakers.TryGetValue(provider, out var b) && nowMs < Interlocked.Read(ref b.OpenUntilMs);

    private void RecordProviderSuccess(string provider)
    {
        var b = _breakers.GetOrAdd(provider, _ => new ProviderBreaker());
        Interlocked.Exchange(ref b.FailStreak, 0);
        Interlocked.Exchange(ref b.OpenUntilMs, 0);
    }

    private void RecordProviderFailure(string provider, long nowMs)
    {
        var b = _breakers.GetOrAdd(provider, _ => new ProviderBreaker());
        if (Interlocked.Increment(ref b.FailStreak) >= 3)
        {
            Interlocked.Exchange(ref b.OpenUntilMs, nowMs + 120_000L);
            Interlocked.Exchange(ref b.FailStreak, 0);
        }
    }

    public MarketBarsService(IMemoryCache cache, ReadRepository read, CommandRepository commands, IOptions<ServerOptions> opt)
    {
        _cache = cache;
        _read = read;
        _commands = commands;
        _opt = opt.Value;
    }

    public static string NormalizeSymbol(string raw)
    {
        var s = (raw ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(s)) return "";
        if (s.EndsWith(".SH") || s.EndsWith(".SZ") || s.EndsWith(".BJ"))
        {
            var code = s[..^3];
            return code.Length == 6 && code.All(char.IsDigit) ? s : "";
        }
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (digits.Length != 6) return "";
        var suffix = digits[0] switch
        {
            '6' => "SH",
            '4' or '8' or '9' => "BJ",
            _ => "SZ"
        };
        return $"{digits}.{suffix}";
    }

    public static string NormalizePeriod(string? raw)
    {
        var p = (raw ?? "60m").Trim().ToLowerInvariant();
        return AllowedPeriods.Contains(p) ? p : "60m";
    }

    public bool CompleteClientRequest(string clientId, ClientBarsReport report)
    {
        if (string.IsNullOrWhiteSpace(report.ReqId)) return false;
        if (_pending.TryRemove(report.ReqId, out var tcs))
        {
            tcs.TrySetResult(report);
            return true;
        }
        return false;
    }

    public async Task<MarketBarsPayload> GetBarsAsync(
        string rawSymbol,
        string? rawPeriod,
        int limit,
        string? preferredClientId,
        bool force,
        CancellationToken ct)
    {
        var symbol = NormalizeSymbol(rawSymbol);
        var period = NormalizePeriod(rawPeriod);
        var count = Math.Clamp(limit <= 0 ? 240 : limit, 30, 500);
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (string.IsNullOrEmpty(symbol))
        {
            return new MarketBarsPayload
            {
                Ok = false, Symbol = rawSymbol, Period = period, Source = "unavailable",
                FetchedAt = nowMs, Msg = "无效的 A 股标的代码（需为 6 位数字，如 600519.SH）"
            };
        }

        var cacheKey = $"mbars:{symbol}:{period}:{count}:{preferredClientId ?? ""}";
        if (!force && _cache.TryGetValue(cacheKey, out MarketBarsPayload? cached) && cached is not null)
            return cached;

        // 1. 尝试在线 QMT 客户端直取
        string? qmtErr = null;
        var qmtResult = await TryFetchFromQmtAsync(symbol, period, count, preferredClientId, nowMs, ct);
        if (qmtResult.Payload is not null)
        {
            CachePayload(cacheKey, period, qmtResult.Payload);
            return qmtResult.Payload;
        }
        qmtErr = qmtResult.Error;

        // 2. 兜底多源公开行情降级链：东财 -> 腾讯(日线) -> 新浪(分钟/日线)
        if (_opt.EnablePublicMarketFallback)
        {
            var errors = new List<string>();
            if (!IsCircuitOpen("eastmoney", nowMs))
            {
                var pub = await TryFetchFromEastmoneyAsync(symbol, period, count, nowMs, ct);
                if (pub.Payload is not null)
                {
                    RecordProviderSuccess("eastmoney");
                    pub.Payload.QualityStatus = "ok";
                    if (!string.IsNullOrEmpty(qmtErr))
                        pub.Payload.Msg = $"QMT 源未就绪（{qmtErr}），已回退东财公开复权行情";
                    CachePayload(cacheKey, period, pub.Payload);
                    return pub.Payload;
                }
                RecordProviderFailure("eastmoney", nowMs);
                errors.Add($"东财:{pub.Error ?? "失败"}");
            }
            else errors.Add("东财:熔断冷却中");

            if (period == "1d" && !IsCircuitOpen("tencent", nowMs))
            {
                var tq = await TryFetchFromTencentDailyAsync(symbol, count, ct);
                if (tq.Payload is not null)
                {
                    RecordProviderSuccess("tencent");
                    tq.Payload.QualityStatus = "fallback";
                    tq.Payload.Msg = $"主源不可用，已自动降级至腾讯公开前复权日线";
                    CachePayload(cacheKey, period, tq.Payload);
                    return tq.Payload;
                }
                RecordProviderFailure("tencent", nowMs);
                errors.Add($"腾讯:{tq.Error ?? "失败"}");
            }

            if (period is "1d" or "60m" or "15m" && !IsCircuitOpen("sina", nowMs))
            {
                var sn = await TryFetchFromSinaAsync(symbol, period, count, ct);
                if (sn.Payload is not null)
                {
                    RecordProviderSuccess("sina");
                    sn.Payload.QualityStatus = "fallback";
                    sn.Payload.Msg = $"主源不可用，已自动降级至新浪公开 K 线";
                    CachePayload(cacheKey, period, sn.Payload);
                    return sn.Payload;
                }
                RecordProviderFailure("sina", nowMs);
                errors.Add($"新浪:{sn.Error ?? "失败"}");
            }

            return new MarketBarsPayload
            {
                Ok = true, Symbol = symbol, Period = period, Source = "unavailable",
                QualityStatus = "unavailable",
                FetchedAt = nowMs,
                Msg = $"暂无可用行情（QMT：{qmtErr ?? "无在线客户端"}；公开降级链：{string.Join(" / ", errors)}）"
            };
        }

        return new MarketBarsPayload
        {
            Ok = true, Symbol = symbol, Period = period, Source = "unavailable",
            FetchedAt = nowMs,
            Msg = $"QMT 客户端不可用（{qmtErr ?? "离线"}），且公开行情兜底已关闭"
        };
    }

    private void CachePayload(string key, string period, MarketBarsPayload payload)
    {
        var ttl = period is "1m" or "timeline" or "15m"
            ? TimeSpan.FromSeconds(15)
            : TimeSpan.FromSeconds(60);
        _cache.Set(key, payload, ttl);
    }

    private async Task<(MarketBarsPayload? Payload, string? Error)> TryFetchFromQmtAsync(
        string symbol, string period, int count, string? preferredClientId, long nowMs, CancellationToken ct)
    {
        try
        {
            long timeoutMs = Math.Max(1, _opt.HeartbeatTimeoutSec) * 1000L;
            string? targetClient = null;
            if (!string.IsNullOrWhiteSpace(preferredClientId))
            {
                var row = await _read.ClientRowAsync(preferredClientId) as IDictionary<string, object?>;
                if (row != null && row.TryGetValue("last_seen", out var lsObj) && lsObj != null)
                {
                    long ls = Convert.ToInt64(lsObj);
                    if (nowMs - ls <= timeoutMs) targetClient = preferredClientId;
                }
            }
            targetClient ??= await _read.FreshestMarketClientAsync(null, nowMs, timeoutMs);
            if (string.IsNullOrEmpty(targetClient))
                return (null, "无在线客户端");

            if (_pending.Count >= 64)
                return (null, "行情队列繁忙");

            var reqId = Guid.NewGuid().ToString("N")[..16];
            var tcs = new TaskCompletionSource<ClientBarsReport>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[reqId] = tcs;

            try
            {
                var qmtPeriod = period == "timeline" ? "1m" : period;
                var qmtCount = period == "timeline" ? 240 : count;
                var cmdPayload = JsonSerializer.Serialize(new { req_id = reqId, symbol, period = qmtPeriod, count = qmtCount });
                await _commands.EnqueueAsync(targetClient, "fetch_bars", cmdPayload, "web:chart", nowMs);

                var waitMs = Math.Clamp(_opt.MarketBarsTimeoutMs, 1000, 15000);
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(waitMs);
                var rep = await tcs.Task.WaitAsync(waitCts.Token);
                if (!string.IsNullOrEmpty(rep.Error))
                    return (null, rep.Error);
                if (rep.Bars is null || rep.Bars.Count == 0)
                    return (null, "客户端返回空 K 线");

                var cleanBars = rep.Bars
                    .Where(b => b.Timestamp > 0 && double.IsFinite(b.Close) && b.Close > 0)
                    .OrderBy(b => b.Timestamp)
                    .ToList();
                var computed = SmcStructureAnalyzer.Analyze(cleanBars);
                return (new MarketBarsPayload
                {
                    Ok = true,
                    Symbol = symbol,
                    Name = rep.Name ?? "",
                    Period = period,
                    Source = "qmt_live",
                    SourceClient = targetClient,
                    FetchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Bars = cleanBars,
                    Structures = rep.Structures is { Count: > 0 } ? rep.Structures : computed.Structures,
                    Obs = rep.Obs is { Count: > 0 } ? rep.Obs : computed.Obs,
                    Fvgs = rep.Fvgs is { Count: > 0 } ? rep.Fvgs : computed.Fvgs,
                    LiquidityPools = rep.LiquidityPools is { Count: > 0 } ? rep.LiquidityPools : (computed.LiquidityPools ?? new()),
                    Atr = computed.Atr
                }, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (null, "等待心跳拉取超时");
            }
            finally
            {
                _pending.TryRemove(reqId, out _);
            }
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private static async Task<(MarketBarsPayload? Payload, string? Error)> TryFetchFromEastmoneyAsync(
        string symbol, string period, int count, long nowMs, CancellationToken ct)
    {
        try
        {
            var parts = symbol.Split('.');
            if (parts.Length != 2) return (null, "代码格式无效");
            var marketPrefix = parts[1] == "SH" ? "1" : "0";
            var secid = $"{marketPrefix}.{parts[0]}";
            var klt = period switch
            {
                "1d" => "101",
                "60m" => "60",
                "15m" => "15",
                "1m" or "timeline" => "1",
                _ => "60"
            };
            var lmt = period == "timeline" ? 242 : count;
            var url = $"https://push2his.eastmoney.com/api/qt/stock/kline/get?secid={secid}&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56&klt={klt}&fqt=1&end=20500101&lmt={lmt}";

            using var resp = await PublicHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
                return (null, $"HTTP {(int)resp.StatusCode}");

            var bytes = await ReadBoundedAsync(resp.Content, 2 * 1024 * 1024, ct);
            using var doc = JsonDocument.Parse(bytes);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return (null, "接口无数据");

            var name = data.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
            if (!data.TryGetProperty("klines", out var klines) || klines.ValueKind != JsonValueKind.Array)
                return (null, "无 K 线数组");

            var bars = ParseEastmoneyKlines(klines);
            if (bars.Count == 0) return (null, "K 线为空");

            // 分时模式仅保留最后一个交易日
            if (period == "timeline")
            {
                var lastDay = TimeZoneInfo.ConvertTimeFromUtc(
                    DateTimeOffset.FromUnixTimeMilliseconds(bars[^1].Timestamp).UtcDateTime, ChinaTz).Date;
                bars = bars.Where(b => TimeZoneInfo.ConvertTimeFromUtc(
                    DateTimeOffset.FromUnixTimeMilliseconds(b.Timestamp).UtcDateTime, ChinaTz).Date == lastDay).ToList();
            }

            var analyzed = SmcStructureAnalyzer.Analyze(bars);
            return (new MarketBarsPayload
            {
                Ok = true,
                Symbol = symbol,
                Name = name,
                Period = period,
                Source = "public_eastmoney",
                FetchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Bars = bars,
                Structures = analyzed.Structures,
                Obs = analyzed.Obs,
                Fvgs = analyzed.Fvgs,
                LiquidityPools = analyzed.LiquidityPools ?? new(),
                Atr = analyzed.Atr
            }, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    internal static List<OhlcvBarDto> ParseEastmoneyKlines(JsonElement klines)
    {
        var list = new List<OhlcvBarDto>();
        foreach (var item in klines.EnumerateArray())
        {
            var raw = item.GetString();
            if (string.IsNullOrEmpty(raw)) continue;
            var cols = raw.Split(',');
            if (cols.Length < 6) continue;
            if (!TryParseChinaTimestamp(cols[0], out var ts)) continue;
            if (!double.TryParse(cols[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var o)) continue;
            if (!double.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var c)) continue;
            if (!double.TryParse(cols[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var h)) continue;
            if (!double.TryParse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var l)) continue;
            if (!double.TryParse(cols[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
            if (o <= 0 || h <= 0 || l <= 0 || c <= 0) continue;
            list.Add(new OhlcvBarDto { Timestamp = ts, Open = o, High = h, Low = l, Close = c, Volume = Math.Max(0, v) });
        }
        return list;
    }

    private static string ToPrefixCode(string symbol)
    {
        var parts = symbol.Split('.');
        if (parts.Length != 2) return "";
        var pfx = parts[1].ToUpperInvariant() switch { "SH" => "sh", "SZ" => "sz", "BJ" => "bj", _ => "sz" };
        return pfx + parts[0];
    }

    private static async Task<(MarketBarsPayload? Payload, string? Error)> TryFetchFromTencentDailyAsync(
        string symbol, int count, CancellationToken ct)
    {
        try
        {
            var pcode = ToPrefixCode(symbol);
            if (string.IsNullOrEmpty(pcode)) return (null, "代码格式无效");
            var url = $"https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param={pcode},day,,,{count},qfq";
            using var resp = await PublicHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return (null, $"HTTP {(int)resp.StatusCode}");
            var bytes = await ReadBoundedAsync(resp.Content, 2 * 1024 * 1024, ct);
            var bars = ParseTencentDailyKlines(bytes, pcode);
            if (bars.Count == 0) return (null, "腾讯K线为空");
            var analyzed = SmcStructureAnalyzer.Analyze(bars);
            return (new MarketBarsPayload
            {
                Ok = true, Symbol = symbol, Name = "", Period = "1d",
                Source = "public_tencent", QualityStatus = "fallback",
                FetchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Bars = bars, Structures = analyzed.Structures, Obs = analyzed.Obs,
                Fvgs = analyzed.Fvgs, LiquidityPools = analyzed.LiquidityPools ?? new(), Atr = analyzed.Atr
            }, null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    internal static List<OhlcvBarDto> ParseTencentDailyKlines(byte[] jsonBytes, string prefixCode)
    {
        var list = new List<OhlcvBarDto>();
        using var doc = JsonDocument.Parse(jsonBytes);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return list;
        if (!data.TryGetProperty(prefixCode, out var node) || node.ValueKind != JsonValueKind.Object) return list;
        JsonElement arr;
        if (!node.TryGetProperty("qfqday", out arr) && !node.TryGetProperty("day", out arr)) return list;
        if (arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var row in arr.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 6) continue;
            var dayStr = row[0].GetString() ?? "";
            if (!TryParseChinaTimestamp(dayStr, out var ts)) continue;
            if (!double.TryParse(row[1].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var o)) continue;
            if (!double.TryParse(row[2].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var c)) continue;
            if (!double.TryParse(row[3].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var h)) continue;
            if (!double.TryParse(row[4].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var l)) continue;
            if (!double.TryParse(row[5].GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
            if (o <= 0 || h <= 0 || l <= 0 || c <= 0) continue;
            list.Add(new OhlcvBarDto { Timestamp = ts, Open = o, High = h, Low = l, Close = c, Volume = Math.Max(0, v) });
        }
        return list;
    }

    private static async Task<(MarketBarsPayload? Payload, string? Error)> TryFetchFromSinaAsync(
        string symbol, string period, int count, CancellationToken ct)
    {
        try
        {
            var pcode = ToPrefixCode(symbol);
            if (string.IsNullOrEmpty(pcode)) return (null, "代码格式无效");
            var scale = period switch { "15m" => "15", "60m" => "60", _ => "240" };
            var url = $"https://money.finance.sina.com.cn/quotes_service/api/json_v2.php/CN_MarketData.getKLineData?symbol={pcode}&scale={scale}&ma=no&datalen={count}";
            using var resp = await PublicHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return (null, $"HTTP {(int)resp.StatusCode}");
            var bytes = await ReadBoundedAsync(resp.Content, 2 * 1024 * 1024, ct);
            var bars = ParseSinaKlines(bytes);
            if (bars.Count == 0) return (null, "新浪K线为空");
            var analyzed = SmcStructureAnalyzer.Analyze(bars);
            return (new MarketBarsPayload
            {
                Ok = true, Symbol = symbol, Name = "", Period = period,
                Source = "public_sina", QualityStatus = "fallback",
                FetchedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Bars = bars, Structures = analyzed.Structures, Obs = analyzed.Obs,
                Fvgs = analyzed.Fvgs, LiquidityPools = analyzed.LiquidityPools ?? new(), Atr = analyzed.Atr
            }, null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    internal static List<OhlcvBarDto> ParseSinaKlines(byte[] jsonBytes)
    {
        var list = new List<OhlcvBarDto>();
        using var doc = JsonDocument.Parse(jsonBytes);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var dayStr = item.TryGetProperty("day", out var dEl) ? dEl.GetString() ?? "" : "";
            if (!TryParseChinaTimestamp(dayStr, out var ts)) continue;
            static bool TryNum(JsonElement obj, string key, out double val)
            {
                val = 0;
                if (!obj.TryGetProperty(key, out var e)) return false;
                if (e.ValueKind == JsonValueKind.Number) return e.TryGetDouble(out val);
                return e.ValueKind == JsonValueKind.String &&
                       double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out val);
            }
            if (!TryNum(item, "open", out var o) || !TryNum(item, "high", out var h) ||
                !TryNum(item, "low", out var l) || !TryNum(item, "close", out var c)) continue;
            TryNum(item, "volume", out var v);
            if (o <= 0 || h <= 0 || l <= 0 || c <= 0) continue;
            list.Add(new OhlcvBarDto { Timestamp = ts, Open = o, High = h, Low = l, Close = c, Volume = Math.Max(0, v) });
        }
        return list;
    }

    internal static bool TryParseChinaTimestamp(string text, out long ms)
    {
        ms = 0;
        var s = text.Trim();
        string[] fmts = { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" };
        if (!DateTime.TryParseExact(s, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return false;
        var dto = new DateTimeOffset(dt, TimeSpan.FromHours(8));
        ms = dto.ToUnixTimeMilliseconds();
        return true;
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int total = 0;
        int read;
        while ((read = await stream.ReadAsync(buf, ct)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new InvalidOperationException("响应体超出大小限制");
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    private static HttpClient CreateHttpClient()
    {
        var hc = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        hc.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 QmtSmcTerminal/2.0");
        return hc;
    }

    private static TimeZoneInfo ResolveChinaTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("China Standard Time"); }
        catch
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai"); }
            catch { return TimeZoneInfo.CreateCustomTimeZone("CST", TimeSpan.FromHours(8), "CST", "CST"); }
        }
    }
}
