using Dapper;
using XbyFund.Core.Models;

namespace XbyFund.Data.Repositories;

public sealed class CommandRepository
{
    private readonly MySqlConnectionFactory _f;
    public CommandRepository(MySqlConnectionFactory f) => _f = f;

    /// <summary>指令入队，返回 cmd_id。</summary>
    public async Task<string> EnqueueAsync(string clientId, string type, string payloadJson,
        string? createdBy, long nowMs)
    {
        var cmdId = "cmd_" + Guid.NewGuid().ToString("N")[..16];
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO commands (client_id, cmd_id, type, payload, status, created_by, created_at)
            VALUES (@clientId, @cmdId, @type, CAST(@payloadJson AS JSON), 'pending', @createdBy, @nowMs)
            """, new { clientId, cmdId, type, payloadJson, createdBy, nowMs });
        return cmdId;
    }

    /// <summary>取待执行指令并标记为 sent（心跳下发）。</summary>
    public async Task<IReadOnlyList<CommandRow>> DequeuePendingAsync(string clientId)
    {
        await using var c = await _f.OpenAsync();
        var rows = (await c.QueryAsync<CommandRow>(
            "SELECT * FROM commands WHERE client_id=@clientId AND status='pending' ORDER BY id",
            new { clientId })).AsList();
        if (rows.Count > 0)
        {
            var ids = rows.Select(r => r.Id).ToArray();
            await c.ExecuteAsync("UPDATE commands SET status='sent' WHERE id IN @ids", new { ids });
        }
        return rows;
    }

    public async Task AckAsync(string clientId, string cmdId, bool ok, string? msg, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            UPDATE commands
            SET status=@status, acked_at=@nowMs,
                result=JSON_OBJECT('ok', @okInt, 'msg', @msg)
            WHERE client_id=@clientId AND cmd_id=@cmdId
            """, new { clientId, cmdId, nowMs, msg, status = ok ? "acked" : "failed", okInt = ok ? 1 : 0 });
    }
}
