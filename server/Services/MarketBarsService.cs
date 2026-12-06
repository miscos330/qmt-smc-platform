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
/// 双源 K 线与 SMC/ICT 结构服务：
/// 1. 主源：向在线 QMT 客户端下发 fetch_bars 指令，直接取实盘同源 md_ex K 线与 Python IctOB/IctFVG/BOS 结构；
/// 2. 兜底源：客户端离线或超时时，若 EnablePublicMarketFallback=true，回退东财公开复权 K 线并用 SmcStructureAnalyzer 标注；
/// 3. 绝不伪造行情：双源均不可用时诚实返回 source="unavailable" 与空数组。
/// </summary>
public sealed class MarketBarsService
{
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

        // 2. 兜底公开行情（可通过 XbyFund:EnablePublicMarketFallback=false 关闭）
        if (_opt.EnablePublicMarketFallback)
        {
            var pub = await TryFetchFromEastmoneyAsync(symbol, period, count, nowMs, ct);
            if (pub.Payload is not null)
            {
                if (!string.IsNullOrEmpty(qmtErr))
                    pub.Payload.Msg = $"QMT 源未就绪（{qmtErr}），已回退公开复权行情";
                CachePayload(cacheKey, period, pub.Payload);
                return pub.Payload;
            }
            return new MarketBarsPayload
            {
                Ok = true, Symbol = symbol, Period = period, Source = "unavailable",
                FetchedAt = nowMs,
                Msg = $"暂无可用行情（QMT：{qmtErr ?? "无在线客户端"}；公开源：{pub.Error ?? "请求失败"}）"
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
