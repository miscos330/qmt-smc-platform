using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using XbyFund.Core.Options;

namespace XbyFund.Data.Services;

/// <summary>
/// 2025-07-07 沪深北交易所《程序化交易管理实施细则》合规 telemetry 聚合器（线程安全单例）。
/// 同时跟踪单账户与全账户聚合（同一实际控制人穿透）的秒级报撤速率、日累计报撤总量与撤单率。
/// </summary>
public sealed class RiskComplianceTracker
{
    public sealed class ClientComplianceSnapshot
    {
        public string ClientId { get; init; } = "";
        public string Day { get; init; } = "";
        public int OrdersToday { get; init; }
        public int CancelsToday { get; init; }
        public int TotalEventsToday => OrdersToday + CancelsToday;
        public int PeakPerSec { get; init; }
        public int BlockedToday { get; init; }
        public double CancelRatio => OrdersToday > 0 ? Math.Round((double)CancelsToday / OrdersToday, 4) : 0.0;
        public bool KillSwitched { get; init; }
        public bool ProtectionLocked { get; init; }
        public string ProtectionReason { get; init; } = "";
        public double RollingDrawdownPct { get; init; }
        public int ProtectionBlockedEntries { get; init; }
        public string Status { get; init; } = "ok"; // ok | warn | critical
        public long UpdatedAtMs { get; init; }
    }

    private sealed class MutableState
    {
        public string Day = "";
        public int OrdersToday;
        public int CancelsToday;
        public int PeakPerSec;
        public int BlockedToday;
        public bool KillSwitched;
        public bool ProtectionLocked;
        public string ProtectionReason = "";
        public double RollingDrawdownPct;
        public int ProtectionBlockedEntries;
        public long UpdatedAtMs;
        public long LastSecBucket;
        public int CurrentSecCount;
        public readonly object Gate = new();
    }

    private readonly ConcurrentDictionary<string, MutableState> _clients = new();
    private readonly ComplianceOptions _opt;
    private volatile bool _globalKillSwitched;

    public RiskComplianceTracker(IOptions<ServerOptions> opt)
    {
        _opt = opt.Value.Compliance ?? new ComplianceOptions();
    }

    public RiskComplianceTracker(ComplianceOptions opt)
    {
        _opt = opt ?? new ComplianceOptions();
    }

    public bool GlobalKillSwitched => _globalKillSwitched;

    public static string DayOf(long unixMs) =>
        DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd");

    public void RecordHeartbeat(string clientId, int ordersToday, int cancelsToday, int peakPerSec,
        int blockedToday, bool killSwitched, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return;
        var day = DayOf(nowMs);
        var st = _clients.GetOrAdd(clientId, _ => new MutableState { Day = day });
        lock (st.Gate)
        {
            RollDay(st, day);
            st.OrdersToday = Math.Max(st.OrdersToday, Math.Max(0, ordersToday));
            st.CancelsToday = Math.Max(st.CancelsToday, Math.Max(0, cancelsToday));
            st.PeakPerSec = Math.Max(st.PeakPerSec, Math.Max(0, peakPerSec));
            st.BlockedToday = Math.Max(st.BlockedToday, Math.Max(0, blockedToday));
            st.KillSwitched = killSwitched;
            st.UpdatedAtMs = nowMs;
        }
    }

    public void RecordProtectionHeartbeat(string clientId, bool locked, string? reason,
        double rollingDrawdownPct, int blockedEntries, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return;
        var day = DayOf(nowMs);
        var st = _clients.GetOrAdd(clientId, _ => new MutableState { Day = day });
        lock (st.Gate)
        {
            RollDay(st, day);
            st.ProtectionLocked = locked;
            st.ProtectionReason = reason ?? "";
            st.RollingDrawdownPct = Math.Round(rollingDrawdownPct, 4);
            st.ProtectionBlockedEntries = Math.Max(st.ProtectionBlockedEntries, Math.Max(0, blockedEntries));
            st.UpdatedAtMs = nowMs;
        }
    }

    public void RecordOrderEvent(string clientId, bool isCancel, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return;
        var day = DayOf(nowMs);
        var sec = nowMs / 1000L;
        var st = _clients.GetOrAdd(clientId, _ => new MutableState { Day = day });
        lock (st.Gate)
        {
            RollDay(st, day);
            if (isCancel) st.CancelsToday++;
            else st.OrdersToday++;
            if (st.LastSecBucket == sec) st.CurrentSecCount++;
            else { st.LastSecBucket = sec; st.CurrentSecCount = 1; }
            if (st.CurrentSecCount > st.PeakPerSec) st.PeakPerSec = st.CurrentSecCount;
            st.UpdatedAtMs = nowMs;
        }
    }

    public void SetKillSwitch(string? clientId, bool active, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            _globalKillSwitched = active;
            foreach (var kv in _clients)
                lock (kv.Value.Gate) { kv.Value.KillSwitched = active; kv.Value.UpdatedAtMs = nowMs; }
            return;
        }
        var day = DayOf(nowMs);
        var st = _clients.GetOrAdd(clientId, _ => new MutableState { Day = day });
        lock (st.Gate)
        {
            RollDay(st, day);
            st.KillSwitched = active;
            st.UpdatedAtMs = nowMs;
        }
        if (!active) _globalKillSwitched = false;
    }

    public string Classify(int totalToday, int peakPerSec, int ordersToday, int cancelsToday, bool killSwitched)
    {
        if (killSwitched) return "critical";
        double ratio = ordersToday >= 20 ? (double)cancelsToday / ordersToday : 0.0;
        if (totalToday >= _opt.DailyHard || peakPerSec >= _opt.PerSecondHard || ratio >= _opt.CancelRatioHard)
            return "critical";
        if (totalToday >= _opt.DailyWarn || peakPerSec >= _opt.PerSecondWarn || ratio >= _opt.CancelRatioWarn)
            return "warn";
        return "ok";
    }

    public object GetFleetSummary(long nowMs)
    {
        var day = DayOf(nowMs);
        var items = new List<ClientComplianceSnapshot>();
        int sumOrders = 0, sumCancels = 0, sumBlocked = 0, sumPeakSec = 0;

        foreach (var kv in _clients.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            lock (kv.Value.Gate)
            {
                RollDay(kv.Value, day);
                var snap = new ClientComplianceSnapshot
                {
                    ClientId = kv.Key,
                    Day = kv.Value.Day,
                    OrdersToday = kv.Value.OrdersToday,
                    CancelsToday = kv.Value.CancelsToday,
                    PeakPerSec = kv.Value.PeakPerSec,
                    BlockedToday = kv.Value.BlockedToday,
                    KillSwitched = kv.Value.KillSwitched || _globalKillSwitched,
                    ProtectionLocked = kv.Value.ProtectionLocked,
                    ProtectionReason = kv.Value.ProtectionReason,
                    RollingDrawdownPct = kv.Value.RollingDrawdownPct,
                    ProtectionBlockedEntries = kv.Value.ProtectionBlockedEntries,
                    Status = Classify(kv.Value.OrdersToday + kv.Value.CancelsToday, kv.Value.PeakPerSec,
                                      kv.Value.OrdersToday, kv.Value.CancelsToday,
                                      kv.Value.KillSwitched || _globalKillSwitched),
                    UpdatedAtMs = kv.Value.UpdatedAtMs
                };
                items.Add(snap);
                sumOrders += snap.OrdersToday;
                sumCancels += snap.CancelsToday;
                sumBlocked += snap.BlockedToday;
                sumPeakSec += snap.PeakPerSec;
            }
        }

        int sumTotal = sumOrders + sumCancels;
        double fleetRatio = sumOrders > 0 ? Math.Round((double)sumCancels / sumOrders, 4) : 0.0;
        var fleetStatus = Classify(sumTotal, sumPeakSec, sumOrders, sumCancels, _globalKillSwitched);

        return new
        {
            day,
            global_kill_switched = _globalKillSwitched,
            status = fleetStatus,
            limits = new
            {
                exchange_hft_per_sec = 300,
                exchange_hft_daily = 20_000,
                per_sec_warn = _opt.PerSecondWarn,
                per_sec_hard = _opt.PerSecondHard,
                daily_warn = _opt.DailyWarn,
                daily_hard = _opt.DailyHard,
                cancel_ratio_warn = _opt.CancelRatioWarn,
                cancel_ratio_hard = _opt.CancelRatioHard,
            },
            aggregate = new
            {
                clients_tracked = items.Count,
                orders_today = sumOrders,
                cancels_today = sumCancels,
                total_events_today = sumTotal,
                sum_peak_per_sec = sumPeakSec,
                blocked_today = sumBlocked,
                cancel_ratio = fleetRatio,
            },
            clients = items
        };
    }

    private static void RollDay(MutableState st, string today)
    {
        if (st.Day == today) return;
        st.Day = today;
        st.OrdersToday = 0;
        st.CancelsToday = 0;
        st.PeakPerSec = 0;
        st.BlockedToday = 0;
        st.CurrentSecCount = 0;
        st.LastSecBucket = 0;
    }
}
