using System.IO;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace XbyFund.Data.Services;

/// <summary>
/// 上市公司公告风险排雷 + 8 宏观行业桶硬上限分散器（Apache-2.0 洁净实现，借鉴 AlphaSift 独立风控层思想）。
/// - 确定性规则层：独立于大模型输出，识别 ST/退市/立案调查/非标审计/大额减持/业绩预亏/司法冻结高质押；
///   高风险（>=70）触发代码级硬否决或分数封顶（<=3.5/10），杜绝大模型幻觉吹票。
/// - 行业正交分散层：按 8 个宏观行业桶施加 max_same_bucket 硬上限，将超限同桶标的顺延至非拥挤行业之后。
/// </summary>
public sealed class AnnouncementRiskService
{
    public sealed record NoticeItem(string Title, string Date, string Category = "", string Source = "eastmoney");

    public sealed record RiskAssessment(
        string Symbol,
        string StockName,
        int RiskPoints,
        string RiskLevel,          // low | medium | high
        bool VetoRecommended,
        double MaxAllowedAiScore,  // 10.0 normally; 3.5 when high-risk red line hit
        List<string> Flags,
        List<string> MatchedTitles,
        string DataQuality);       // ok | degraded | offline

    private static readonly (string Flag, int Points, string[] Keywords)[] RiskRules =
    {
        ("st_delisting", 100, new[] { "*ST", "ST", "退市风险警示", "终止上市", "退市整理", "面值退市" }),
        ("regulatory_investigation", 100, new[] { "立案调查", "证监会立案", "重大违法", "行政处罚事先告知", "被留置", "涉嫌信息披露违法" }),
        ("audit_nonstandard", 80, new[] { "无法表示意见", "否定意见", "保留意见", "资金占用", "违规担保", "内控否定" }),
        ("high_pledge_freeze", 45, new[] { "司法冻结", "轮候冻结", "强制平仓", "质押违约", "高比例质押", "股份被拍卖" }),
        ("major_reduction", 45, new[] { "减持计划", "拟减持", "清仓减持", "大股东减持", "集中竞价减持" }),
        ("earnings_loss", 40, new[] { "业绩预亏", "首亏", "续亏", "由盈转亏", "大幅预减", "大额商誉减值" }),
    };

    private static readonly Dictionary<string, string[]> MacroBuckets = new(StringComparer.Ordinal)
    {
        ["金融"] = new[] { "银行", "券商", "证券", "保险", "信托", "多元金融", "金融" },
        ["地产链"] = new[] { "地产", "房地产", "建材", "家居", "物业", "建筑装饰", "水泥" },
        ["新能源"] = new[] { "新能源", "光伏", "锂电", "锂矿", "电池", "储能", "风电", "氢能", "电网" },
        ["AI算力"] = new[] { "AI", "算力", "光模块", "CPO", "服务器", "数据中心", "大模型", "人工智能", "液冷" },
        ["消费"] = new[] { "白酒", "食品", "饮料", "家电", "零售", "旅游", "酒店", "免税", "消费", "农业", "养殖" },
        ["医药"] = new[] { "医药", "医疗", "创新药", "中药", "CXO", "器械", "生物制品" },
        ["半导体"] = new[] { "半导体", "芯片", "集成电路", "存储", "EDA", "光刻", "封测", "电子" },
        ["周期制造"] = new[] { "有色", "煤炭", "石油", "化工", "钢铁", "航运", "军工", "机械", "汽车", "机器人", "稀土" },
    };

    private static readonly HttpClient PublicHttp = CreateHttpClient();
    private readonly ILogger<AnnouncementRiskService>? _log;
    private long _circuitOpenUntilMs;

    public AnnouncementRiskService(ILogger<AnnouncementRiskService>? log = null)
    {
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
        c.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://data.eastmoney.com/");
        return c;
    }

    /// <summary>纯函数评估：根据股票名称与近期公告标题计算风险分、红线标签和 AI 分数硬上限。</summary>
    public static RiskAssessment EvaluateRisk(
        string symbol,
        string? stockName,
        IEnumerable<NoticeItem> notices,
        string dataQuality = "ok")
    {
        var name = (stockName ?? "").Trim();
        int points = 0;
        var flags = new List<string>();
        var flagSet = new HashSet<string>(StringComparer.Ordinal);
        var matchedTitles = new List<string>();

        // 1) Stock name immediate ST/delisting check
        var upperName = name.ToUpperInvariant();
        if (upperName.Contains("ST") || upperName.Contains("退"))
        {
            points += 100;
            if (flagSet.Add("st_delisting")) flags.Add("st_delisting");
            matchedTitles.Add($"名称警示:{name}");
        }

        // 2) Scan recent announcement titles
        foreach (var n in notices)
        {
            var title = (n.Title ?? "").Trim();
            if (string.IsNullOrEmpty(title)) continue;
            var upperTitle = title.ToUpperInvariant();
            foreach (var (flag, rulePts, keywords) in RiskRules)
            {
                bool hit = false;
                foreach (var kw in keywords)
                {
                    if (kw is "ST" or "*ST")
                    {
                        // Avoid false matches on generic English words inside announcement titles
                        if (upperTitle.Contains("*ST") || upperTitle.Contains("实施退市风险警示") || upperTitle.Contains("实施其他风险警示"))
                        {
                            hit = true;
                            break;
                        }
                    }
                    else if (title.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    {
                        hit = true;
                        break;
                    }
                }
                if (hit)
                {
                    if (flagSet.Add(flag))
                    {
                        points += rulePts;
                        flags.Add(flag);
                    }
                    if (matchedTitles.Count < 8)
                        matchedTitles.Add($"[{n.Date}] {title}");
                }
            }
        }

        int cappedPts = Math.Min(100, points);
        string level = cappedPts >= 70 ? "high" : (cappedPts >= 35 ? "medium" : "low");
        bool veto = cappedPts >= 70;
        double maxScore = veto ? 3.5 : (cappedPts >= 35 ? 6.5 : 10.0);

        return new RiskAssessment(
            symbol,
            name,
            cappedPts,
            level,
            veto,
            maxScore,
            flags,
            matchedTitles,
            dataQuality);
    }

    /// <summary>将细分行业或概念映射到 8 个宏观行业桶；未命中时返回原板块名或空串。</summary>
    public static string MapSectorBucket(string? sector, string? concept = null)
    {
        var combined = $"{sector ?? ""} {concept ?? ""}".Trim();
        if (string.IsNullOrEmpty(combined)) return "";
        foreach (var (bucket, kws) in MacroBuckets)
        {
            foreach (var kw in kws)
            {
                if (combined.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    return bucket;
            }
        }
        return (sector ?? "").Trim();
    }

    /// <summary>
    /// 8 行业桶硬上限重排：保留原始优先级顺序，但每个宏观桶内超过 maxSameBucket 的标的顺延到所有未超限标的之后。
    /// 未标注行业的标的及固定保留股不受桶上限限制。
    /// </summary>
    public static (List<T> Ordered, List<string> DeferredNotes) ApplyBucketHardCap<T>(
        IReadOnlyList<T> rankedItems,
        Func<T, string?> sectorSelector,
        Func<T, string> codeSelector,
        Func<T, bool>? exemptSelector = null,
        int maxSameBucket = 2)
    {
        if (rankedItems.Count == 0 || maxSameBucket <= 0)
            return (rankedItems.ToList(), new List<string>());

        var within = new List<T>(rankedItems.Count);
        var overflow = new List<T>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var deferredByBucket = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var item in rankedItems)
        {
            if (exemptSelector != null && exemptSelector(item))
            {
                within.Add(item);
                continue;
            }
            var bucket = MapSectorBucket(sectorSelector(item));
            if (string.IsNullOrEmpty(bucket))
            {
                within.Add(item);
                continue;
            }
            counts[bucket] = counts.TryGetValue(bucket, out var c) ? c + 1 : 1;
            if (counts[bucket] <= maxSameBucket)
            {
                within.Add(item);
            }
            else
            {
                overflow.Add(item);
                if (!deferredByBucket.TryGetValue(bucket, out var list))
                    deferredByBucket[bucket] = list = new List<string>();
                list.Add(codeSelector(item));
            }
        }

        within.AddRange(overflow);
        var notes = deferredByBucket
            .Select(kv => $"行业桶[{kv.Key}]超限(max={maxSameBucket})顺延: {string.Join(",", kv.Value)}")
            .ToList();
        return (within, notes);
    }

    /// <summary>拉取单只 A 股近 lookbackDays 天公开公告（东方财富公告接口，带限流与熔断降级，永不抛致命异常）。</summary>
    public async Task<RiskAssessment> AssessSymbolAsync(
        string symbol,
        string? stockName = null,
        int lookbackDays = 30,
        CancellationToken ct = default)
    {
        var norm = MarketBarsService.NormalizeSymbol(symbol);
        var digits = norm.Contains('.') ? norm.Split('.')[0] : symbol.Trim();
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (nowMs < Interlocked.Read(ref _circuitOpenUntilMs))
            return EvaluateRisk(norm, stockName, Array.Empty<NoticeItem>(), "degraded");

        var notices = new List<NoticeItem>();
        string quality = "ok";
        try
        {
            var url = $"https://np-anotice-stock.eastmoney.com/api/security/ann?sr=-1&page_size=20&page_index=1&ann_type=A&client_source=web&stock_list={digits}&f_node=0&s_node=0";
            using var resp = await PublicHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                quality = "degraded";
            }
            else
            {
                var bytes = await ReadBoundedAsync(resp.Content, 1024 * 1024, ct);
                notices = ParseEastmoneyNotices(bytes, DateOnly.FromDateTime(DateTime.Now).AddDays(-Math.Clamp(lookbackDays, 7, 180)));
            }
        }
        catch (Exception ex)
        {
            quality = "degraded";
            Interlocked.Exchange(ref _circuitOpenUntilMs, nowMs + 60_000L);
            _log?.LogDebug(ex, "[ann-risk] fetch failed for {Symbol}", norm);
        }

        return EvaluateRisk(norm, stockName, notices, quality);
    }

    internal static List<NoticeItem> ParseEastmoneyNotices(byte[] jsonBytes, DateOnly cutoffDate)
    {
        var list = new List<NoticeItem>();
        using var doc = JsonDocument.Parse(jsonBytes);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return list;
        if (!data.TryGetProperty("list", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in arr.EnumerateArray())
        {
            var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            var rawDate = item.TryGetProperty("notice_date", out var d) ? d.GetString() ?? "" : "";
            var dayStr = rawDate.Length >= 10 ? rawDate[..10] : rawDate;
            if (DateOnly.TryParse(dayStr, out var nd) && nd < cutoffDate)
                continue;
            if (!string.IsNullOrWhiteSpace(title))
                list.Add(new NoticeItem(title, dayStr));
        }
        return list;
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
