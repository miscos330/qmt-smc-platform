using Dapper;

namespace XbyFund.Data.Repositories;

/// <summary>股票池增删记录仓储（入池/移除记录 + 原因）。收盘后自动更新与人工保存全局池
/// 时写入；「入池/移除记录」页据此查询某股何时入池、何时因何被移除。</summary>
public sealed class PoolChangeLogRepository
{
    private readonly MySqlConnectionFactory _f;
    public PoolChangeLogRepository(MySqlConnectionFactory f) => _f = f;

    public readonly record struct Entry(string Symbol, string? Name, string Action, string? Reason, string? Source);

    /// <summary>批量写入某日的池变更记录。返回写入条数。</summary>
    public async Task<int> InsertManyAsync(string date, IEnumerable<Entry> changes)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rows = changes
            .Where(c => !string.IsNullOrWhiteSpace(c.Symbol) && !string.IsNullOrWhiteSpace(c.Action))
            .Select(c => new
            {
                date,
                symbol = c.Symbol,
                name = string.IsNullOrWhiteSpace(c.Name) ? null : c.Name,
                action = c.Action,
                reason = string.IsNullOrWhiteSpace(c.Reason) ? null : c.Reason,
                source = string.IsNullOrWhiteSpace(c.Source) ? null : c.Source,
                now
            })
            .ToList();
        if (rows.Count == 0) return 0;
        await using var c = await _f.OpenAsync();
        return await c.ExecuteAsync("""
            INSERT INTO pool_change_log (event_date, symbol, name, action, reason, source, created_at)
            VALUES (@date, @symbol, @name, @action, @reason, @source, @now)
            """, rows);
    }

    /// <summary>查询池变更记录：可按日期、动作、代码/名称关键词过滤；按时间倒序。</summary>
    public async Task<IReadOnlyList<dynamic>> ListAsync(string? date, string? action, string? q, int limit)
    {
        if (limit <= 0 || limit > 5000) limit = 1000;
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT id, event_date, symbol, name, action, reason, source, created_at
            FROM pool_change_log
            WHERE (@date IS NULL OR event_date = @date)
              AND (@action IS NULL OR action = @action)
              AND (@q IS NULL OR symbol LIKE CONCAT('%', @q, '%') OR name LIKE CONCAT('%', @q, '%'))
            ORDER BY id DESC
            LIMIT @limit
            """, new { date, action, q, limit })).AsList();
    }
}
