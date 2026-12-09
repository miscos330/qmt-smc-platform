using System.Text.Json;
using XbyFund.Core.Options;
using XbyFund.Data.Services;
using Xunit;

namespace QmtSmc.Tests;

public sealed class UpgradeP0Tests
{
    [Fact]
    public void TradingCalendarService_HandlesHolidaysWeekendsAndReverseRepoInterestDays()
    {
        var cal = new TradingCalendarService();

        // Weekend is never a trading day
        Assert.False(cal.IsTradingDay(new DateOnly(2026, 12, 5))); // Sat
        Assert.False(cal.IsTradingDay(new DateOnly(2026, 12, 6))); // Sun
        Assert.True(cal.IsTradingDay(new DateOnly(2026, 12, 7)));  // Mon

        // Legal holiday (2026 National Day Oct 1..7) is closed
        Assert.False(cal.IsTradingDay(new DateOnly(2026, 10, 1)));
        Assert.False(cal.IsTradingDay(new DateOnly(2026, 10, 7)));
        Assert.True(cal.IsTradingDay(new DateOnly(2026, 9, 30)));
        Assert.True(cal.IsTradingDay(new DateOnly(2026, 10, 8)));

        // AddTradingDays skips full holiday break cleanly
        Assert.Equal(new DateOnly(2026, 10, 8), cal.AddTradingDays(new DateOnly(2026, 9, 30), 1));
        Assert.Equal(new DateOnly(2026, 9, 30), cal.AddTradingDays(new DateOnly(2026, 10, 8), -1));

        // CSDC 1-day reverse repo interest days:
        // Normal Mon (2026-12-07): T+1 Tue -> T+2 Wed = 1 day
        Assert.Equal(1, cal.ReverseRepoInterestDays(new DateOnly(2026, 12, 7)));
        // Normal Thu (2026-12-10): T+1 Fri -> T+2 Mon = 3 days
        Assert.Equal(3, cal.ReverseRepoInterestDays(new DateOnly(2026, 12, 10)));
        // Normal Fri (2026-12-11): T+1 Mon -> T+2 Tue = 1 day
        Assert.Equal(1, cal.ReverseRepoInterestDays(new DateOnly(2026, 12, 11)));
        // T-2 before National Day (2026-09-29 Tue): T+1 Sep 30 -> T+2 Oct 8 = 8 days!
        Assert.Equal(8, cal.ReverseRepoInterestDays(new DateOnly(2026, 9, 29)));

        // Dynamic holiday merge works
        Assert.Equal(1, cal.MergeExtraHolidays("2028-01-03"));
        Assert.False(cal.IsTradingDay(new DateOnly(2028, 1, 3)));
    }

    [Fact]
    public void OrderReconciler_AggregatesSplitChildFillsAndIsolatesReverseRepo()
    {
        long t0 = 1765000000000L;
        var rows = new List<OrderReconciler.OrderLite>
        {
            // Single 600-share buy intent @ 100.00 sliced/filled in 3 child fills
            new("c1", "Alpha", "600519.SH", "贵州茅台", "buy", "strategy", 100.00, 600, 0, t0, "submitted", "smc_ob"),
            new("c1", "Alpha", "600519.SH", "贵州茅台", "buy", "broker", 100.05, 200, 5.0, t0 + 1000, "filled", ""),
            new("c1", "Alpha", "600519.SH", "贵州茅台", "buy", "broker", 100.10, 200, 5.0, t0 + 2500, "filled", ""),
            new("c1", "Alpha", "600519.SH", "贵州茅台", "buy", "broker", 100.15, 200, 5.0, t0 + 4000, "filled", ""),
            // Reverse repo cash management orders must be isolated from equity reconciliation
            new("c1", "Alpha", "204001.SH", "GC001", "sell", "strategy", 2.15, 1000, 0, t0 + 5000, "submitted", "XBY_REPO"),
            new("c1", "Alpha", "204001.SH", "GC001", "sell", "broker", 2.15, 1000, 1.0, t0 + 5500, "filled", "XBY_REPO"),
        };

        var rpt = OrderReconciler.Reconcile(rows, windowMs: 10 * 60_000L, isolateCashMgmt: true);
        Assert.Equal(1, rpt.IntentCount);
        Assert.Equal(3, rpt.BrokerCount);
        Assert.Equal(1, rpt.MatchedCount);
        Assert.Equal(0, rpt.UnmatchedIntents);
        Assert.Equal(0, rpt.OrphanBrokerFills);
        Assert.Equal(1.0, rpt.MatchRate);
        Assert.Equal(2, rpt.CashMgmtOrders);

        var pair = Assert.Single(rpt.Pairs);
        Assert.Equal("matched", pair.Status);
        Assert.Equal(600, pair.FillQty);
        Assert.Equal(3, pair.FillCount);
        Assert.Equal(100.10, pair.FillPrice);
        Assert.Equal(10.0, pair.SlippageBps);
        Assert.Equal(60.0, pair.SlippageYuan);
        Assert.Equal(15.0, pair.Fee);
    }

    [Fact]
    public void RiskComplianceTracker_RecordsProtectionLockTelemetry()
    {
        var tracker = new RiskComplianceTracker(new ComplianceOptions());
        long now = 1765000000000L;
        tracker.RecordHeartbeat("cli_p", 10, 2, 1, 0, false, now);
        tracker.RecordProtectionHeartbeat("cli_p", true, "stoploss_guard", 0.042, 3, now + 500);

        var json = JsonSerializer.Serialize(tracker.GetFleetSummary(now + 1000));
        using var doc = JsonDocument.Parse(json);
        var cli = doc.RootElement.GetProperty("clients")[0];
        Assert.True(cli.GetProperty("ProtectionLocked").GetBoolean());
        Assert.Equal("stoploss_guard", cli.GetProperty("ProtectionReason").GetString());
        Assert.Equal(0.042, cli.GetProperty("RollingDrawdownPct").GetDouble());
        Assert.Equal(3, cli.GetProperty("ProtectionBlockedEntries").GetInt32());
    }
}
