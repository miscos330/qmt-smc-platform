using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using XbyFund.Core.Options;
using XbyFund.Data.Repositories;

namespace XbyFund.Data;

/// <summary>
/// 全局服务端设置（接入密钥）的内存缓存。启动时从 DB 载入；缺失时自动生成 128-bit 随机密钥。
/// 接入密钥 = 客户端连接的防 CC 闸门（先于 HMAC/账户校验）。单例。
/// </summary>
public sealed class ServerSettings
{
    public const string AccessKeyName = "access_key";

    private readonly SettingsRepository _repo;
    private readonly string _configuredKey;
    private volatile string _accessKey = "";

    public ServerSettings(SettingsRepository repo, IOptions<ServerOptions> opt)
    {
        _repo = repo;
        _configuredKey = (opt.Value.DefaultAccessKey ?? "").Trim();
    }

    public string AccessKey => _accessKey;

    /// <summary>启动载入；不存在时优先取配置，否则自动生成随机 128-bit 密钥并持久化。</summary>
    public async Task LoadAsync()
    {
        var k = await _repo.GetAsync(AccessKeyName);
        if (string.IsNullOrWhiteSpace(k))
        {
            k = string.IsNullOrWhiteSpace(_configuredKey) ? NewKey() : _configuredKey;
            await _repo.SetAsync(AccessKeyName, k);
        }
        _accessKey = k;
    }

    /// <summary>重置接入密钥（生成新串、持久化、刷新缓存），返回新密钥。</summary>
    public async Task<string> ResetAsync()
    {
        var k = NewKey();
        await _repo.SetAsync(AccessKeyName, k);
        _accessKey = k;
        return k;
    }

    public static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
}
