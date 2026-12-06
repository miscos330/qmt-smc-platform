using Dapper;

namespace XbyFund.Data.Repositories;

/// <summary>
/// 客户端连接事件日志（运行日志）：连接/断开/注册/授权等。
/// 与 operation_logs（管理员配置审计）分离，专供「运行日志」视图按日查看。
/// </summary>
public sealed class ConnectionEventRepository
{
    private readonly MySqlConnectionFactory _f;
    public ConnectionEventRepository(MySqlConnectionFactory f) => _f = f;

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public async Task LogAsync(string clientId, string? account, string? name,
        string @event, string? detailJson, string? ip)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO connection_events (client_id, account, name, event, detail, ip, ts)
            VALUES (@clientId, @account, @name, @event,
                    CASE WHEN @detailJson IS NULL THEN NULL ELSE CAST(@detailJson AS JSON) END, @ip, @ts)
            """, new { clientId, account, name, @event, detailJson, ip, ts = NowMs() });
    }

    /// <summary>按时间窗（含客户过滤）倒序查运行日志，默认上限 500。</summary>
    public async Task<IReadOnlyList<dynamic>> ListAsync(long? fromMs, long? toMs, string? clientId, int limit = 500)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT ts, client_id, account, name, event, detail, ip
            FROM connection_events
            WHERE (@fromMs IS NULL OR ts >= @fromMs)
              AND (@toMs   IS NULL OR ts <= @toMs)
              AND (@clientId IS NULL OR client_id = @clientId)
            ORDER BY ts DESC
            LIMIT @limit
            """, new { fromMs, toMs, clientId, limit })).AsList();
    }
}
