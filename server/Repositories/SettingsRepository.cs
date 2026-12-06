using Dapper;

namespace XbyFund.Data.Repositories;

/// <summary>server_settings 键值读写（接入密钥等全局设置）。</summary>
public sealed class SettingsRepository
{
    private readonly MySqlConnectionFactory _f;
    public SettingsRepository(MySqlConnectionFactory f) => _f = f;

    public async Task<string?> GetAsync(string key)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstOrDefaultAsync<string?>(
            "SELECT sval FROM server_settings WHERE skey=@key", new { key });
    }

    public async Task SetAsync(string key, string value)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO server_settings (skey, sval, updated_at) VALUES (@key, @value, @ts)
            ON DUPLICATE KEY UPDATE sval=VALUES(sval), updated_at=VALUES(updated_at)
            """, new { key, value, ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
    }
}
