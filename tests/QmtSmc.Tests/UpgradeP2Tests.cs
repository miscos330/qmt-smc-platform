using System.Text;
using XbyFund.Core.Contracts;
using XbyFund.Data.Services;
using Xunit;

namespace QmtSmc.Tests;

public sealed class UpgradeP2Tests
{
    [Fact]
    public void MarketBarsService_ParsesTencentAndSinaFallbackKlines()
    {
        var tencentJson = """
        {
          "code": 0,
          "data": {
            "sh600519": {
              "qfqday": [
                ["2026-12-04", "1500.00", "1520.00", "1530.00", "1495.00", "32100.00"],
                ["2026-12-05", "1520.00", "1545.50", "1550.00", "1515.00", "41200.00"]
              ]
            }
          }
        }
        """;
        var tqBars = MarketBarsService.ParseTencentDailyKlines(Encoding.UTF8.GetBytes(tencentJson), "sh600519");
        Assert.Equal(2, tqBars.Count);
        Assert.Equal(1500.00, tqBars[0].Open);
        Assert.Equal(1520.00, tqBars[0].Close);
        Assert.Equal(1530.00, tqBars[0].High);
        Assert.Equal(1495.00, tqBars[0].Low);
        Assert.True(tqBars[1].Timestamp > tqBars[0].Timestamp);

        var sinaJson = """
        [
          {"day":"2026-12-04 10:30:00","open":"20.10","high":"20.50","low":"20.00","close":"20.40","volume":"120000"},
          {"day":"2026-12-04 11:30:00","open":"20.40","high":"20.80","low":"20.30","close":"20.75","volume":"150000"}
        ]
        """;
        var snBars = MarketBarsService.ParseSinaKlines(Encoding.UTF8.GetBytes(sinaJson));
        Assert.Equal(2, snBars.Count);
        Assert.Equal(20.10, snBars[0].Open);
        Assert.Equal(20.75, snBars[1].Close);
        Assert.True(snBars[1].Timestamp > snBars[0].Timestamp);
    }

    [Fact]
    public void MarketSentimentService_ComputesRegimeBrokenRateAndAdvisorySizeFactor()
    {
        // Freezing / ice market
        var ice = MarketSentimentService.ComputeSnapshot(
            "2026-12-08", limitUpCount: 15, limitDownCount: 65, brokenLimitUpCount: 30,
            maxConsecBoards: 2, prevLimitUpPremiumPct: -3.5, totalTurnoverYi: 6500);
        Assert.Equal("ice", ice.Regime);
        Assert.Equal(0.50, ice.AdvisorySizeFactor);
        Assert.Equal(66.67, ice.BrokenRatePct);
        Assert.Equal("complete", ice.QualityStatus);

        // Warm healthy bullish market
        var warm = MarketSentimentService.ComputeSnapshot(
            "2026-12-09", limitUpCount: 85, limitDownCount: 4, brokenLimitUpCount: 15,
            maxConsecBoards: 6, prevLimitUpPremiumPct: 3.2, totalTurnoverYi: 15000);
        Assert.True(warm.Regime is "warm" or "euphoric");
        Assert.True(warm.SentimentScore >= 70.0);
        Assert.Equal(15.0, warm.BrokenRatePct);

        // Partial completeness flagged transparently
        var partial = MarketSentimentService.ComputeSnapshot(
            "2026-12-09", 40, 0, 0, 3, null, null,
            completeness: new Dictionary<string, bool>
            {
                ["limit_up"] = true, ["limit_down"] = false, ["broken"] = false, ["prev_premium"] = false
            });
        Assert.Equal("partial", partial.QualityStatus);
    }

    [Fact]
    public void DeepSeekService_GroundedPromptAndDeterministicRiskGuardrailCap()
    {
        var bars = new List<OhlcvBarDto>
        {
            new() { Timestamp = 1764000000000L, Open = 10.0, High = 10.5, Low = 9.9, Close = 10.2, Volume = 100000 },
            new() { Timestamp = 1764086400000L, Open = 10.2, High = 11.0, Low = 10.1, Close = 10.8, Volume = 180000 },
        };
        var highRisk = AnnouncementRiskService.EvaluateRisk("600001.SH", "示例股", new[]
        {
            new AnnouncementRiskService.NoticeItem("关于公司收到证监会立案调查通知书的公告", "2026-12-05")
        });

        var prompt = DeepSeekService.BuildContextGroundedScorePrompt("600001.SH", "示例股", bars, highRisk, "金融");
        Assert.Contains("立案调查", prompt);
        Assert.Contains("bull_thesis", prompt);
        Assert.Contains("invalidation_rule", prompt);

        // Even if the LLM hallucinates 9.2/10, deterministic guardrail hard-caps it to <= 3.5!
        var fakeLlmReply = """
        ```json
        {
          "score": 9.2,
          "confidence": 0.85,
          "sector": "金融",
          "bull_thesis": "短期强势放量突破",
          "bear_risks": ["存在立案调查风险"],
          "invalidation_rule": "跌破 9.90 止损"
        }
        ```
        """;
        var eval = DeepSeekService.ParseAndGuardStructuredEvaluation("600001.SH", fakeLlmReply, highRisk);
        Assert.True(eval.ParsedFromJson);
        Assert.True(eval.GuardrailApplied);
        Assert.Equal(9.2, eval.RawScore);
        Assert.Equal(3.5, eval.Score);
        Assert.Contains("regulatory_investigation", eval.RiskFlags);

        // Missing invalidation rule on clean stock caps score at <= 6.0
        var clean = AnnouncementRiskService.EvaluateRisk("600519.SH", "贵州茅台", Array.Empty<AnnouncementRiskService.NoticeItem>());
        var noInvReply = """{"score": 8.5, "confidence": 0.8, "sector": "白酒", "bull_thesis": "好公司", "bear_risks": [], "invalidation_rule": ""}""";
        var eval2 = DeepSeekService.ParseAndGuardStructuredEvaluation("600519.SH", noInvReply, clean);
        Assert.True(eval2.GuardrailApplied);
        Assert.Equal(6.0, eval2.Score);
    }
}
