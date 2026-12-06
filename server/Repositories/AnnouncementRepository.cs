using Dapper;

namespace XbyFund.Data.Repositories;

public sealed class AnnouncementRepository
{
    private readonly MySqlConnectionFactory _f;
    public AnnouncementRepository(MySqlConnectionFactory f) => _f = f;

    /// <summary>enabledOnly=true 仅返回启用的（给客户）；否则全部（给 admin）。</summary>
    public async Task<IReadOnlyList<dynamic>> ListAsync(bool enabledOnly)
    {
        await using var c = await _f.OpenAsync();
        var where = enabledOnly ? "WHERE enabled=1" : "";
        return (await c.QueryAsync($"""
            SELECT id, title, content, popup, enabled, created_at, updated_at
            FROM announcements {where} ORDER BY id DESC
            """)).AsList();
    }

    public async Task<long> UpsertAsync(long? id, string title, string? content, bool popup, bool enabled, string? by)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using var c = await _f.OpenAsync();
        if (id is { } existing && existing > 0)
        {
            await c.ExecuteAsync("""
                UPDATE announcements SET title=@title, content=@content, popup=@popup, enabled=@enabled, updated_at=@now
                WHERE id=@existing
                """, new { title, content, popup, enabled, now, existing });
            return existing;
        }
        return await c.ExecuteScalarAsync<long>("""
            INSERT INTO announcements (title, content, popup, enabled, created_by, created_at, updated_at)
            VALUES (@title, @content, @popup, @enabled, @by, @now, @now);
            SELECT LAST_INSERT_ID();
            """, new { title, content, popup, enabled, by, now });
    }

    public async Task DeleteAsync(long id)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("DELETE FROM announcements WHERE id=@id", new { id });
    }
}
