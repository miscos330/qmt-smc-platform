using System.Collections.Concurrent;

namespace XbyFund.Core.Security;

/// <summary>
/// 有界登录失败锁定器：按 (IP, 归一化小写用户名) 计数；窗口过期后自动重置计数；防大小写绕过与随机用户名 OOM。
/// </summary>
public sealed class LoginThrottle
{
    private readonly ConcurrentDictionary<string, (int Fails, long Until)> _entries = new();
    private readonly int _maxFails;
    private readonly long _lockMs;
    private readonly int _maxEntries;
    private long _lastSweep;

    public LoginThrottle(int maxFails = 5, long lockMs = 10 * 60 * 1000, int maxEntries = 10_000)
    {
        _maxFails = Math.Max(1, maxFails);
        _lockMs = Math.Max(1_000, lockMs);
        _maxEntries = Math.Max(32, maxEntries);
    }

    public static string MakeKey(string? ip, string? username)
    {
        var normIp = string.IsNullOrWhiteSpace(ip) ? "unknown" : ip.Trim().ToLowerInvariant();
        var normUser = (username ?? "").Trim().ToLowerInvariant();
        if (normUser.Length > 128) normUser = normUser[..128];
        return $"{normIp}|{normUser}";
    }

    public bool IsLocked(string? ip, string? username, long nowMs)
    {
        var key = MakeKey(ip, username);
        if (!_entries.TryGetValue(key, out var st))
            return false;
        if (st.Until <= nowMs)
        {
            _entries.TryRemove(key, out _);
            return false;
        }
        return st.Fails >= _maxFails;
    }

    public int RecordFailure(string? ip, string? username, long nowMs)
    {
        Sweep(nowMs, force: _entries.Count >= _maxEntries);
        var key = MakeKey(ip, username);
        if (!_entries.ContainsKey(key) && _entries.Count >= _maxEntries)
            return _maxFails;

        var updated = _entries.AddOrUpdate(
            key,
            _ => (1, nowMs + _lockMs),
            (_, old) => old.Until <= nowMs ? (1, nowMs + _lockMs) : (old.Fails + 1, nowMs + _lockMs));
        return updated.Fails;
    }

    public void Clear(string? ip, string? username)
    {
        _entries.TryRemove(MakeKey(ip, username), out _);
    }

    public int Count => _entries.Count;

    private void Sweep(long nowMs, bool force)
    {
        if (!force && nowMs - Interlocked.Read(ref _lastSweep) < 60_000) return;
        Interlocked.Exchange(ref _lastSweep, nowMs);
        foreach (var kv in _entries)
            if (kv.Value.Until <= nowMs)
                _entries.TryRemove(kv.Key, out _);
    }
}
