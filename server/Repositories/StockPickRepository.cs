using Dapper;

namespace XbyFund.Data.Repositories;

/// <summary>DeepSeek 每日选股记录仓储。每次「更新股票池」发现的候选写入 stock_picks，
/// 「选股历史」页据此查询。(discovery_date, stock_code) 唯一 -> 同日重跑覆盖刷新。</summary>
public sealed class StockPickRepository
{
    private readonly MySqlConnectionFactory _f;
    public StockPickRepository(MySqlConnectionFactory f) => _f = f;

    /// <summary>批量写入某日选股记录（同日同代码 upsert 覆盖）。返回写入条数。</summary>
    public async Task<int> InsertManyAsync(string date,
        IEnumerable<(string code, string name, string board, string concept, string reason)> picks,
        string? model)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rows = picks
            .Where(p => !string.IsNullOrWhiteSpace(p.code))
            .Select(p => new
            {
                date,
                code = p.code,
                name = string.IsNullOrWhiteSpace(p.name) ? null : p.name,
                board = string.IsNullOrWhiteSpace(p.board) ? null : p.board,
                concept = string.IsNullOrWhiteSpace(p.concept) ? null : p.concept,
                reason = string.IsNullOrWhiteSpace(p.reason) ? null : p.reason,
                model,
                now
            })
            .ToList();
        if (rows.Count == 0) return 0;
        await using var c = await _f.OpenAsync();
        return await c.ExecuteAsync("""
            INSERT INTO stock_picks
              (discovery_date, stock_code, stock_name, board, concept, reason, model, created_at)
            VALUES (@date, @code, @name, @board, @concept, @reason, @model, @now)
            ON DUPLICATE KEY UPDATE
              stock_name=VALUES(stock_name), board=VALUES(board), concept=VALUES(concept),
              reason=VALUES(reason), model=VALUES(model), created_at=VALUES(created_at)
            """, rows);
    }

    /// <summary>查询选股历史：可按日期、代码/名称关键词过滤；按日期倒序。</summary>
    public async Task<IReadOnlyList<dynamic>> ListAsync(string? date, string? q, int limit)
    {
        if (limit <= 0 || limit > 5000) limit = 1000;
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT id, discovery_date, stock_code, stock_name, board, concept, reason, model, created_at
            FROM stock_picks
            WHERE (@date IS NULL OR discovery_date = @date)
              AND (@q IS NULL OR stock_code LIKE CONCAT('%', @q, '%') OR stock_name LIKE CONCAT('%', @q, '%')
                   OR board LIKE CONCAT('%', @q, '%') OR concept LIKE CONCAT('%', @q, '%'))
            ORDER BY discovery_date DESC, id ASC
            LIMIT @limit
            """, new { date, q, limit })).AsList();
    }

    /// <summary>所有有记录的选股日期（倒序），供前端日期下拉。</summary>
    public async Task<IReadOnlyList<string>> DatesAsync(int limit = 120)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<string>("""
            SELECT discovery_date FROM stock_picks
            GROUP BY discovery_date ORDER BY discovery_date DESC LIMIT @limit
            """, new { limit })).AsList();
    }

    /// <summary>取每只股票最近一次选股记录的 板块/概念/理由（按 id 最大=最新入库）。
    /// 供股票池导出用：代码 -> (board, concept, reason)。</summary>
    public async Task<IReadOnlyDictionary<string, (string? Board, string? Concept, string? Reason)>> LatestInfoMapAsync()
    {
        await using var c = await _f.OpenAsync();
        var rows = await c.QueryAsync("""
            SELECT s.stock_code AS code, s.board, s.concept, s.reason
            FROM stock_picks s
            JOIN (SELECT stock_code, MAX(id) AS mid FROM stock_picks GROUP BY stock_code) t
              ON s.id = t.mid
            """);
        var map = new Dictionary<string, (string?, string?, string?)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
            map[(string)r.code] = ((string?)r.board, (string?)r.concept, (string?)r.reason);
        return map;
    }
}
