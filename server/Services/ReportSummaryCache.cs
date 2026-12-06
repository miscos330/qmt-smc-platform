using System.Collections.Concurrent;

namespace XbyFund.Data.Services;

/// <summary>报表 FIFO 汇总缓存（续195 性能）。report/summary|symbols 每次加载都对全量 orders
/// 实时重算 FIFO；此缓存按 key(clientId??__all__ + 类型) 缓存结果，TTL 兜底 + 写入即失效
/// （IngestRepository 的 orders/positions/account 落库后 Invalidate() bump epoch，防成交后滞后）。</summary>
public sealed class ReportSummaryCache
{
    private long _epoch;
    private readonly ConcurrentDictionary<string, (long Epoch, DateTime Ts, object Val)> _map = new();
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(45);

    /// <summary>任何写入后调用：使所有缓存条目失效。</summary>
    public void Invalidate() => Interlocked.Increment(ref _epoch);

    public async Task<object> GetOrComputeAsync(string key, Func<Task<object>> compute)
    {
        var ep = Interlocked.Read(ref _epoch);
        if (_map.TryGetValue(key, out var e) && e.Epoch == ep && (DateTime.UtcNow - e.Ts) < Ttl)
            return e.Val;
        var val = await compute();
        _map[key] = (ep, DateTime.UtcNow, val);
        return val;
    }
}
