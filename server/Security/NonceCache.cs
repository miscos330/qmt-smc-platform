using System.Collections.Concurrent;

namespace XbyFund.Core.Security;

/// <summary>
/// 近 N 分钟 nonce 去重，防重放（有界容量，防内存耗尽 DoS）。
/// 调用方必须先完成 HMAC 签名校验，再调用 TryRegister。
/// </summary>
public sealed class NonceCache
{
    public const int DefaultMaxEntries = 100_000;

    private readonly ConcurrentDictionary<string, long> _seen = new();
    private readonly int _maxEntries;
    private long _lastSweep;

    public NonceCache(int maxEntries = DefaultMaxEntries)
    {
        _maxEntries = Math.Max(16, maxEntries);
    }

    public int Count => _seen.Count;

    /// <summary>记录 nonce；若已存在（重放）或容量耗尽无法回收则返回 false。</summary>
    public bool TryRegister(string nonce, long nowMs, long ttlMs)
    {
        if (string.IsNullOrWhiteSpace(nonce) || nonce.Length > 128)
            return false;

        Sweep(nowMs, force: _seen.Count >= _maxEntries);

        // 若该键存在但已过期，允许替换更新
        if (_seen.TryGetValue(nonce, out var existingExp))
        {
            if (existingExp >= nowMs)
                return false;
            return _seen.TryUpdate(nonce, nowMs + ttlMs, existingExp);
        }

        if (_seen.Count >= _maxEntries)
            return false;

        return _seen.TryAdd(nonce, nowMs + ttlMs);
    }

    private void Sweep(long nowMs, bool force)
    {
        if (!force && nowMs - Interlocked.Read(ref _lastSweep) < 60_000) return;
        Interlocked.Exchange(ref _lastSweep, nowMs);
        foreach (var kv in _seen)
            if (kv.Value < nowMs)
                _seen.TryRemove(kv.Key, out _);
    }
}

/// <summary>客户端 HMAC 密钥的内存存储（register 时派生写入；不持久化，重启后客户端需重新 register）。单例。</summary>
public sealed class ClientSecretStore
{
    private readonly ConcurrentDictionary<string, byte[]> _keys = new();

    public void Set(string clientId, byte[] hmacKey) => _keys[clientId] = hmacKey;

    public bool TryGet(string clientId, out byte[] hmacKey) => _keys.TryGetValue(clientId, out hmacKey!);

    public void Remove(string clientId) => _keys.TryRemove(clientId, out _);
}
