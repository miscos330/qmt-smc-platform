using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Options;
using XbyFund.Core.Contracts;
using XbyFund.Core.Options;
using XbyFund.Core.Security;
using XbyFund.Data;
using XbyFund.Data.Repositories;
using XbyFund.Data.Services;
using Xunit;

namespace QmtSmc.Tests;

public sealed class SecurityAndComplianceTests
{
    [Fact]
    public void HmacAuthenticator_DerivesConsistentKeyAndDetectsQueryTampering()
    {
        var key = HmacAuthenticator.DeriveKey("TestPass!2026", "acct_01");
        var sig = HmacAuthenticator.ComputeSignature(key, "GET", "/api/v1/client/config?v=1", "1700000000000", "n1", "");

        Assert.True(HmacAuthenticator.VerifySignature(key, "GET", "/api/v1/client/config?v=1", "1700000000000", "n1", "", sig));
        Assert.False(HmacAuthenticator.VerifySignature(key, "GET", "/api/v1/client/config?v=2", "1700000000000", "n1", "", sig));
        Assert.False(HmacAuthenticator.VerifySignature(key, "POST", "/api/v1/client/config?v=1", "1700000000000", "n1", "", sig));
    }

    [Fact]
    public void NonceCache_BlocksReplay_AllowsPostExpiry_AndRespectsBound()
    {
        var cache = new NonceCache(maxEntries: 16);
        Assert.True(cache.TryRegister("c1:a", 1000, 5000));
        Assert.False(cache.TryRegister("c1:a", 2000, 5000));
        Assert.True(cache.TryRegister("c1:a", 7000, 5000)); // expired -> reusable

        for (int i = 0; i < 15; i++)
            Assert.True(cache.TryRegister($"c1:k{i}", 7000, 60_000));

        // 16 entries active -> next distinct nonce rejected until expiry
        Assert.False(cache.TryRegister("c1:overflow", 7001, 60_000));
        // After expiry, forced sweep reclaims slots
        Assert.True(cache.TryRegister("c1:reclaimed", 70_000, 60_000));
    }

    [Fact]
    public void CsrfGuard_ValidatesConstantTimeAndScopesMutatingRoutes()
    {
        var tok = CsrfGuard.GenerateToken();
        Assert.True(tok.Length >= 24);
        Assert.True(CsrfGuard.Validate(tok, tok));
        Assert.False(CsrfGuard.Validate(tok, tok + "x"));
        Assert.False(CsrfGuard.Validate("", ""));

        Assert.False(CsrfGuard.RequiresValidation("GET", "/api/web/positions"));
        Assert.False(CsrfGuard.RequiresValidation("POST", "/api/auth/login"));
        Assert.False(CsrfGuard.RequiresValidation("POST", "/api/web/deepseek/job/notify"));
        Assert.False(CsrfGuard.RequiresValidation("POST", "/api/v1/client/orders"));
        Assert.True(CsrfGuard.RequiresValidation("POST", "/api/web/orders/clear"));
        Assert.True(CsrfGuard.RequiresValidation("POST", "/api/web/risk/kill-switch"));
        Assert.True(CsrfGuard.RequiresValidation("POST", "/api/auth/logout"));
    }

    [Fact]
    public void LoginThrottle_NormalizesCase_ResetsAfterExpiry_AndIsolatesByIp()
    {
        var throttle = new LoginThrottle(maxFails: 3, lockMs: 10_000, maxEntries: 64);
        throttle.RecordFailure("1.2.3.4", "Admin", 1000);
        throttle.RecordFailure("1.2.3.4", "admin", 2000);
        Assert.False(throttle.IsLocked("1.2.3.4", "ADMIN", 2500));

        throttle.RecordFailure("1.2.3.4", " ADMIN ", 3000);
        Assert.True(throttle.IsLocked("1.2.3.4", "admin", 3500));
        Assert.False(throttle.IsLocked("5.6.7.8", "admin", 3500)); // different IP not locked

        // Once expired (3000 + 10000 = 13000), a single new typo must NOT re-lock immediately
        Assert.False(throttle.IsLocked("1.2.3.4", "admin", 13_001));
        var countAfterExpiry = throttle.RecordFailure("1.2.3.4", "admin", 13_002);
        Assert.Equal(1, countAfterExpiry);
        Assert.False(throttle.IsLocked("1.2.3.4", "admin", 13_003));
    }

    [Fact]
    public void DataMasker_MasksSymbolsAndNamesRecursively()
    {
        Assert.Equal("6****9", DataMasker.MaskCode("600519.SH"));
        Assert.Equal("贵***", DataMasker.MaskName("贵州茅台"));

        var raw = """[{"symbol":"688981.SH","name":"中芯国际","qty":200}]""";
        var masked = DataMasker.MaskJsonString(raw);
        using var doc = JsonDocument.Parse(masked);
        var item = doc.RootElement[0];
        Assert.Equal("6****1", item.GetProperty("symbol").GetString());
        Assert.Equal("中***", item.GetProperty("name").GetString());
        Assert.DoesNotContain("688981", masked);
        Assert.DoesNotContain("中芯国际", masked);
    }

    [Fact]
    public void DeepSeekService_HasNoHardcodedKey_DisablesCliByDefault_AndGuardsPathTraversal()
    {
        Assert.Equal("", DeepSeekService.DefaultKey);
        var opts = Options.Create(new ServerOptions());
        Assert.False(opts.Value.EnableCliRunner);
        Assert.Equal("", opts.Value.DefaultAdminPassword);
        Assert.Equal("", opts.Value.DefaultAccessKey);

        var factory = new MySqlConnectionFactory(opts);
        var svc = new DeepSeekService(new SettingsRepository(factory), opts);
        Assert.False(svc.IsCliRunnerEnabled);
        Assert.True(svc.VerifyNotifyToken(svc.NotifyToken));
        Assert.False(svc.VerifyNotifyToken("wrong-token"));

        var baseDir = Path.Combine(Path.GetTempPath(), "qmt_smc_path_test");
        var safe = DeepSeekService.SafeJoinInDir(baseDir, @"..\..\evil.txt");
        Assert.NotNull(safe);
        Assert.Equal(Path.GetFullPath(Path.Combine(baseDir, "evil.txt")), safe);
        Assert.Null(DeepSeekService.SafeJoinInDir(baseDir, ".."));
    }

    [Fact]
    public void RiskComplianceTracker_AggregatesFleetAndFlagsThresholds()
    {
        var tracker = new RiskComplianceTracker(new ComplianceOptions
        {
            PerSecondWarn = 50,
            PerSecondHard = 150,
            DailyWarn = 12_000,
            DailyHard = 18_000,
            CancelRatioWarn = 0.60,
            CancelRatioHard = 0.80,
        });
        long day1 = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.FromHours(8)).ToUnixTimeMilliseconds();
        tracker.RecordHeartbeat("cli_a", 6000, 1000, 20, 0, false, day1);
        tracker.RecordHeartbeat("cli_b", 5500, 500, 15, 1, false, day1);

        // Fleet total = 13,000 >= 12,000 warn (same beneficial owner penetration!)
        var json = JsonSerializer.Serialize(tracker.GetFleetSummary(day1));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("warn", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(13_000, doc.RootElement.GetProperty("aggregate").GetProperty("total_events_today").GetInt32());

        // Kill-switch elevates status to critical immediately
        tracker.SetKillSwitch(null, true, day1 + 1000);
        using var doc2 = JsonDocument.Parse(JsonSerializer.Serialize(tracker.GetFleetSummary(day1 + 1000)));
        Assert.True(doc2.RootElement.GetProperty("global_kill_switched").GetBoolean());
        Assert.Equal("critical", doc2.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void CsrfGuard_ProtectsSignalRNegotiate()
    {
        Assert.True(CsrfGuard.RequiresValidation("POST", "/hubs/terminal/negotiate"));
        Assert.False(CsrfGuard.RequiresValidation("GET", "/hubs/terminal"));
    }

    [Fact]
    public void MarketBarsService_NormalizesSymbolsAndParsesEastmoneyKlines()
    {
        Assert.Equal("600519.SH", MarketBarsService.NormalizeSymbol("600519"));
        Assert.Equal("000001.SH", MarketBarsService.NormalizeSymbol("000001.SH"));
        Assert.Equal("000001.SZ", MarketBarsService.NormalizeSymbol("000001"));
        Assert.Equal("688981.SH", MarketBarsService.NormalizeSymbol("688981"));
        Assert.Equal("920001.BJ", MarketBarsService.NormalizeSymbol("920001"));
        Assert.Equal("", MarketBarsService.NormalizeSymbol("INVALID"));

        using var doc = JsonDocument.Parse("""["2026-12-04 10:30,10.00,10.50,10.60,9.90,12345","2026-12-04 11:30,10.50,10.80,10.90,10.40,23456"]""");
        var bars = MarketBarsService.ParseEastmoneyKlines(doc.RootElement);
        Assert.Equal(2, bars.Count);
        Assert.Equal(10.00, bars[0].Open);
        Assert.Equal(10.50, bars[0].Close);
        Assert.Equal(10.60, bars[0].High);
        Assert.Equal(9.90, bars[0].Low);
        Assert.True(bars[1].Timestamp > bars[0].Timestamp);
    }

    [Fact]
    public void SmcStructureAnalyzer_DetectsBullishFvgAndBosAndAtr()
    {
        var bars = new List<OhlcvBarDto>();
        long baseTs = 1764000000000L;
        for (int i = 0; i < 60; i++)
        {
            double wave = Math.Sin(i * 0.45) * 1.2;
            double trend = i * 0.08 + (i >= 35 ? 1.5 : 0.0);
            double o = 20.0 + wave + trend;
            double c = o + (i % 3 == 0 ? -0.18 : 0.22);
            double h = Math.Max(o, c) + 0.15;
            double l = Math.Min(o, c) - 0.15;
            bars.Add(new OhlcvBarDto
            {
                Timestamp = baseTs + i * 3600_000L,
                Open = o, High = h, Low = l, Close = c, Volume = 50000 + i * 200
            });
        }
        var res = SmcStructureAnalyzer.Analyze(bars);
        Assert.Equal(60, res.Atr.Count);
        Assert.True(res.Atr[^1].Value > 0);
        Assert.Contains(res.Fvgs, f => f.Bull && f.Top > f.Bottom);
        Assert.NotEmpty(res.Structures);
    }

    [Fact]
    public void AlertWebhookService_ValidatesUrlsMasksTokensAndFormatsPayloads()
    {
        Assert.True(AlertWebhookService.IsSafeWebhookUrl("https://open.feishu.cn/open-apis/bot/v2/hook/abc1234567890", out _));
        Assert.False(AlertWebhookService.IsSafeWebhookUrl("http://169.254.169.254/latest/meta-data/", out _));
        Assert.False(AlertWebhookService.IsSafeWebhookUrl("http://169.254.12.34/hook", out _));
        Assert.False(AlertWebhookService.IsSafeWebhookUrl("http://[fe80::1]/hook", out _));
        Assert.False(AlertWebhookService.IsSafeWebhookUrl("http://metadata.google.internal/", out _));
        Assert.False(AlertWebhookService.IsSafeWebhookUrl("file:///etc/passwd", out _));
        Assert.False(AlertWebhookService.IsSafeWebhookUrl("", out _));

        var masked = AlertWebhookService.MaskUrl("https://oapi.dingtalk.com/robot/send?access_token=super_secret_token");
        Assert.DoesNotContain("super_secret_token", masked);
        Assert.EndsWith("?••••", masked);

        var maskedPath = AlertWebhookService.MaskUrl("https://open.feishu.cn/open-apis/bot/v2/hook/9f8e7d6c5b4a3210");
        Assert.DoesNotContain("9f8e7d6c5b4a", maskedPath);
        Assert.Contains("••••", maskedPath);

        long ts = 1765000000000L;
        foreach (var kind in new[] { "feishu", "wecom", "dingtalk", "telegram", "generic" })
        {
            var ch = new AlertChannelConfig { Kind = kind, ChatId = "123456" };
            var json = AlertWebhookService.BuildPayloadJson(ch, "P0", "Kill-Switch", "test body", ts);
            using var doc = JsonDocument.Parse(json);
            Assert.Contains("Kill-Switch", json);
            if (kind == "feishu")
                Assert.Equal("red", doc.RootElement.GetProperty("card").GetProperty("header").GetProperty("template").GetString());
            if (kind == "telegram")
                Assert.Equal("123456", doc.RootElement.GetProperty("chat_id").GetString());
        }
    }

    [Fact]
    public void OrderReconciler_MatchesPairsComputesAdverseSlippageAndFlagsDiscrepancies()
    {
        long t0 = 1765000000000L;
        var rows = new List<OrderReconciler.OrderLite>
        {
            // Buy intent @ 100.00 -> filled @ 100.10 (+10 bps adverse, +20 RMB on 200 shares)
            new("c1", "Demo-Alpha", "600519.SH", "贵州茅台", "buy", "strategy", 100.00, 200, 0, t0, "submitted", "ict_fvg"),
            new("c1", "Demo-Alpha", "600519.SH", "贵州茅台", "buy", "broker", 100.10, 200, 5.0, t0 + 1200, "filled", ""),
            // Sell intent @ 50.00 -> filled @ 49.90 (+20 bps adverse, qty mismatch 300 vs 200)
            new("c1", "Demo-Alpha", "300750.SZ", "宁德时代", "sell", "strategy", 50.00, 300, 0, t0 + 60_000, "submitted", "atr_stop"),
            new("c1", "Demo-Alpha", "300750.SZ", "宁德时代", "sell", "broker", 49.90, 200, 7.5, t0 + 62_500, "part_filled", ""),
            // Missing intent (no broker fill inside window)
            new("c1", "Demo-Alpha", "688981.SH", "中芯国际", "buy", "strategy", 80.00, 200, 0, t0 + 120_000, "submitted", "smc_bos"),
            // Orphan broker fill (outside window / manual trade)
            new("c2", "Demo-Beta", "000858.SZ", "五粮液", "buy", "broker", 140.00, 100, 5.0, t0 + 180_000, "filled", "manual"),
            // Canceled intent should be ignored
            new("c1", "Demo-Alpha", "601318.SH", "中国平安", "buy", "strategy", 55.00, 100, 0, t0 + 200_000, "canceled", ""),
        };

        var rpt = OrderReconciler.Reconcile(rows, windowMs: 10 * 60_000L);
        Assert.Equal(3, rpt.IntentCount);
        Assert.Equal(3, rpt.BrokerCount);
        Assert.Equal(2, rpt.MatchedCount);
        Assert.Equal(1, rpt.UnmatchedIntents);
        Assert.Equal(1, rpt.OrphanBrokerFills);
        Assert.Equal(15.0, rpt.AvgSlippageBps);
        Assert.Equal(40.0, rpt.TotalSlippageYuan);
        Assert.Equal(17.5, rpt.TotalFee);
        Assert.Contains(rpt.Pairs, p => p.Symbol == "600519.SH" && p.Status == "matched" && p.LatencyMs == 1200);
        Assert.Contains(rpt.Pairs, p => p.Symbol == "300750.SZ" && p.Status == "qty_mismatch" && p.SlippageBps == 20.0);
        Assert.Single(rpt.MissingIntents);
        Assert.Equal("688981.SH", rpt.MissingIntents[0].Symbol);
        Assert.Single(rpt.OrphanFills);
        Assert.Equal("000858.SZ", rpt.OrphanFills[0].Symbol);
    }
}
