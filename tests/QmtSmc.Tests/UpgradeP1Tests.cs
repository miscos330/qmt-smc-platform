using XbyFund.Core.Contracts;
using XbyFund.Data.Services;
using Xunit;

namespace QmtSmc.Tests;

public sealed class UpgradeP1Tests
{
    [Fact]
    public void AnnouncementRiskService_VetoesRedLinesAndEnforces8BucketHardCap()
    {
        // 1) ST + Regulatory Investigation triggers high-risk veto and 3.5 AI cap
        var bad = AnnouncementRiskService.EvaluateRisk("600001.SH", "*ST示例", new[]
        {
            new AnnouncementRiskService.NoticeItem("关于收到中国证监会立案调查告知书的公告", "2026-12-01"),
            new AnnouncementRiskService.NoticeItem("控股股东大股东减持计划公告", "2026-12-03"),
        });
        Assert.Equal("high", bad.RiskLevel);
        Assert.True(bad.VetoRecommended);
        Assert.Equal(3.5, bad.MaxAllowedAiScore);
        Assert.Contains("st_delisting", bad.Flags);
        Assert.Contains("regulatory_investigation", bad.Flags);
        Assert.Contains("major_reduction", bad.Flags);

        // 2) Clean announcement passes as low risk
        var clean = AnnouncementRiskService.EvaluateRisk("600519.SH", "贵州茅台", new[]
        {
            new AnnouncementRiskService.NoticeItem("关于召开2026年第一次临时股东大会的通知", "2026-12-05")
        });
        Assert.Equal("low", clean.RiskLevel);
        Assert.False(clean.VetoRecommended);
        Assert.Equal(10.0, clean.MaxAllowedAiScore);

        // 3) 8-macro-bucket hard cap pushes overcrowded sector picks behind diverse sectors
        var ranked = new List<(string Code, string Sector, bool Keep)>
        {
            ("601398.SH", "银行", false),
            ("601939.SH", "银行", false),
            ("601288.SH", "证券", false), // 3rd in 金融 bucket -> deferred when max=2
            ("688981.SH", "半导体", false),
            ("300750.SZ", "新能源锂电", false),
        };
        var (ordered, notes) = AnnouncementRiskService.ApplyBucketHardCap(
            ranked, x => x.Sector, x => x.Code, x => x.Keep, maxSameBucket: 2);
        Assert.Equal("601288.SH", ordered[^1].Code);
        Assert.Equal("688981.SH", ordered[2].Code);
        Assert.Single(notes);
    }

    [Fact]
    public void PickOutcomeEvaluator_ComputesNextOpenExcessReturnsAndFlagsLimitUp()
    {
        var baseDay = new DateTimeOffset(2026, 11, 2, 15, 0, 0, TimeSpan.FromHours(8));
        var stockBars = new List<OhlcvBarDto>();
        var benchBars = new List<OhlcvBarDto>();
        for (int i = 0; i < 25; i++)
        {
            long ts = baseDay.AddDays(i).ToUnixTimeMilliseconds();
            double px = 10.0 + i * 0.25;
            stockBars.Add(new OhlcvBarDto { Timestamp = ts, Open = px, High = px + 0.4, Low = px - 0.2, Close = px + 0.1, Volume = 100000 });
            double bpx = 4000.0 + i * 10.0;
            benchBars.Add(new OhlcvBarDto { Timestamp = ts, Open = bpx, High = bpx + 20, Low = bpx - 20, Close = bpx + 5, Volume = 5000000 });
        }

        var res = PickOutcomeEvaluator.EvaluateSingle("2026-11-02", "600519.SH", "茅台", "deepseek-v4", "ai", stockBars, benchBars);
        Assert.Null(res.UntradableReason);
        Assert.Equal("2026-11-03", res.AnchorDate);
        Assert.NotNull(res.RetT5);
        Assert.NotNull(res.ExcessT5);
        Assert.NotNull(res.RetT10);
        Assert.NotNull(res.RetT20);
        Assert.True(res.RetT5 > 0);
        Assert.True(res.MfePct >= res.RetT5);

        // One-tick limit-up on next_open must be flagged untradable
        var limBars = new List<OhlcvBarDto>
        {
            new() { Timestamp = baseDay.ToUnixTimeMilliseconds(), Open = 10.0, High = 10.2, Low = 9.8, Close = 10.0, Volume = 100000 },
            new() { Timestamp = baseDay.AddDays(1).ToUnixTimeMilliseconds(), Open = 11.0, High = 11.0, Low = 11.0, Close = 11.0, Volume = 5000 },
        };
        var limRes = PickOutcomeEvaluator.EvaluateSingle("2026-11-02", "600519.SH", "茅台", "deepseek-v4", "ai", limBars);
        Assert.Equal("untradable_limit_up", limRes.UntradableReason);
        Assert.Null(limRes.RetT5);

        var cohorts = PickOutcomeEvaluator.Summarize(new[] { res, limRes });
        var allCohort = cohorts.First(c => c.Cohort == "all");
        Assert.Equal(2, allCohort.TotalPicks);
        Assert.Equal(1, allCohort.TradablePicks);
        Assert.Equal(1, allCohort.UntradableLimitUp);
    }

    [Fact]
    public void ReportService_IsolatesReverseRepoFromEquityMetrics()
    {
        var orders = new List<ReportOrderRow>
        {
            new() { ClientId = "c1", Symbol = "600519.SH", Side = "buy", FillPrice = 100m, FillVolume = 100, Fee = 5m, OrderTime = 1000 },
            new() { ClientId = "c1", Symbol = "600519.SH", Side = "sell", FillPrice = 110m, FillVolume = 100, Fee = 10m, OrderTime = 2000 },
            new() { ClientId = "c1", Symbol = "204001.SH", Side = "sell", FillPrice = 2.1m, FillVolume = 1000, Fee = 1m, OrderTime = 3000, Note = "XBY_REPO" },
            new() { ClientId = "c1", Symbol = "131810.SZ", Side = "sell", FillPrice = 2.0m, FillVolume = 1000, Fee = 1m, OrderTime = 4000, Note = "XBY_REPO" },
        };
        var nav = new List<ReportNavDay>
        {
            new() { Day = "2026-12-07", TotalAsset = 100000m },
            new() { Day = "2026-12-08", TotalAsset = 100985m },
        };
        var sum = ReportService.Summary(orders, nav);
        Assert.Equal(1, sum.RoundTrips);
        Assert.Equal(2, sum.TradeCount);       // only equity trades counted!
        Assert.Equal(15m, sum.TotalFee);       // equity fees only
        Assert.Equal(2, sum.CashMgmtCount);    // reverse repo counted separately
        Assert.Equal(2m, sum.CashMgmtFee);
        Assert.Equal(1.0m, sum.WinRate);
    }

    [Fact]
    public void SmcStructureAnalyzer_ComputesObVolumeStrengthAndCausalLiquidityPools()
    {
        var bars = new List<OhlcvBarDto>();
        long baseTs = 1764000000000L;
        // Construct two equal lows around 18.0 separated by a bounce, then a sweep wick below 18.0 closing above
        double[] closes =
        {
            20.0, 19.6, 19.2, 18.8, 18.4, 18.1, 18.5, 19.0, 19.4, 19.8,
            19.5, 19.1, 18.7, 18.3, 18.12, 18.6, 19.1, 19.5, 20.1, 20.5,
            20.2, 19.8, 19.2, 18.6, 18.2, 18.9, 19.7, 20.6, 21.2, 21.8,
            21.5, 21.0, 21.4, 22.0, 22.6, 23.0, 22.8, 23.2, 23.6, 24.0
        };
        for (int i = 0; i < closes.Length; i++)
        {
            double c = closes[i];
            double o = i == 0 ? c : (closes[i - 1] + c) * 0.5;
            double h = Math.Max(o, c) + 0.18;
            double l = Math.Min(o, c) - (i == 24 ? 0.55 : 0.08); // bar 24 sweeps below ~18.0 and closes at 18.2
            bars.Add(new OhlcvBarDto
            {
                Timestamp = baseTs + i * 3600_000L,
                Open = o, High = h, Low = l, Close = c,
                Volume = 50000 + (i == 24 ? 180000 : i * 1000)
            });
        }

        var res = SmcStructureAnalyzer.Analyze(bars);
        Assert.NotNull(res.LiquidityPools);
        Assert.Contains(res.LiquidityPools!, p => p.Bull && p.Touches >= 2);
        if (res.Obs.Count > 0)
            Assert.Contains(res.Obs, ob => ob.VolumeRatio.HasValue && ob.VolumeRatio.Value > 0);
    }
}
