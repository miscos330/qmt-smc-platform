using Dapper;

namespace XbyFund.Data.Repositories;

/// <summary>操作审计（所有写操作必记，需求 §6.7/§7）。</summary>
public sealed class AuditRepository
{
    private readonly MySqlConnectionFactory _f;
    public AuditRepository(MySqlConnectionFactory f) => _f = f;

    public async Task LogAsync(long? userId, string? clientId, string action, string? detailJson, string? ip)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO operation_logs (user_id, client_id, action, detail, ip, ts)
            VALUES (@userId, @clientId, @action, CAST(@detailJson AS JSON), @ip, @ts)
            """, new
        {
            userId, clientId, action, detailJson, ip,
            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
    }
}
