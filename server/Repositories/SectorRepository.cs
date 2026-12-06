using Dapper;

namespace XbyFund.Data.Repositories;

/// <summary>板块本地库（DeepSeek 定义为准）+ 潜在板块扫描记录。板块热度另从 stock_picks 当日 board 分组算。</summary>
public sealed class SectorRepository
{
    private readonly MySqlConnectionFactory _f;
    public SectorRepository(MySqlConnectionFactory f) => _f = f;

    /// <summary>板块→股票 upsert（重复出现累计 hit_count + 刷新 last_date）。</summary>
    public async Task UpsertStocksAsync(
        IEnumerable<(string sector, string code, string? name, string source, bool isRep)> rows,
        string date, long nowMs)
    {
        var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.sector) && !string.IsNullOrWhiteSpace(r.code))
            .Select(r => new { sector = r.sector.Trim(), code = r.code, name = r.name,
                source = r.source, isRep = r.isRep ? 1 : 0, date, nowMs }).ToList();
        if (list.Count == 0) return;
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO sector_stocks
              (sector, stock_code, stock_name, source, is_rep, first_date, last_date, hit_count, created_at, updated_at)
            VALUES (@sector, @code, @name, @source, @isRep, @date, @date, 1, @nowMs, @nowMs)
            ON DUPLICATE KEY UPDATE
              stock_name=COALESCE(VALUES(stock_name), stock_name),
              source=VALUES(source), is_rep=GREATEST(is_rep, VALUES(is_rep)),
              last_date=VALUES(last_date), hit_count=hit_count+1, updated_at=VALUES(updated_at)
            """, list);
    }

    /// <summary>潜在板块扫描记录（当日覆盖幂等）。</summary>
    public async Task InsertScansAsync(
        IEnumerable<(string sector, string code, string? name, int rank)> rows,
        string date, string? model, long nowMs)
    {
        var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.sector) && !string.IsNullOrWhiteSpace(r.code))
            .Select(r => new { date, sector = r.sector.Trim(), code = r.code, name = r.name,
                rank = r.rank, model, nowMs }).ToList();
        if (list.Count == 0) return;
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO sector_scans (scan_date, sector, stock_code, stock_name, is_rep, rank_no, model, created_at)
            VALUES (@date, @sector, @code, @name, 1, @rank, @model, @nowMs)
            ON DUPLICATE KEY UPDATE stock_name=VALUES(stock_name), rank_no=VALUES(rank_no),
              model=VALUES(model), created_at=VALUES(created_at)
            """, list);
    }

    /// <summary>按板块查股票（sector 空=列全部板块及其股票，按 hit_count 降序）。</summary>
    public async Task<IReadOnlyList<dynamic>> StocksAsync(string? sector, int limit = 1000)
    {
        if (limit <= 0 || limit > 5000) limit = 1000;
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT sector, stock_code, stock_name, source, is_rep, first_date, last_date, hit_count
            FROM sector_stocks
            WHERE (@sector IS NULL OR sector=@sector)
            ORDER BY sector, hit_count DESC, is_rep DESC, stock_code
            LIMIT @limit
            """, new { sector, limit })).AsList();
    }

    /// <summary>板块清单 + 每板块股票数（供板块库下拉/概览）。</summary>
    public async Task<IReadOnlyList<dynamic>> SectorListAsync()
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT sector, COUNT(*) AS stock_count, SUM(hit_count) AS total_hits, MAX(last_date) AS last_date
            FROM sector_stocks GROUP BY sector ORDER BY total_hits DESC, stock_count DESC
            """)).AsList();
    }

    /// <summary>潜在板块扫描记录（可按日期）。</summary>
    public async Task<IReadOnlyList<dynamic>> ScansAsync(string? date, int limit = 1000)
    {
        if (limit <= 0 || limit > 5000) limit = 1000;
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT scan_date, sector, stock_code, stock_name, rank_no, model, created_at
            FROM sector_scans
            WHERE (@date IS NULL OR scan_date=@date)
            ORDER BY scan_date DESC, sector, rank_no
            LIMIT @limit
            """, new { date, limit })).AsList();
    }

    public async Task<IReadOnlyList<string>> ScanDatesAsync(int limit = 120)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<string>(
            "SELECT scan_date FROM sector_scans GROUP BY scan_date ORDER BY scan_date DESC LIMIT @limit",
            new { limit })).AsList();
    }

    /// <summary>板块热度：从 stock_picks 最近 lookbackDays 天的 board 分组计数（含今日）。
    /// 返回 板块名(board) -> 出现票数。板块名以 DeepSeek 的 board 为准。</summary>
    public async Task<IReadOnlyDictionary<string, int>> HeatMapAsync(string todayDate, int lookbackDays)
    {
        if (lookbackDays < 1) lookbackDays = 1;
        await using var c = await _f.OpenAsync();
        var rows = await c.QueryAsync("""
            SELECT board AS Board, COUNT(DISTINCT stock_code) AS Cnt
            FROM stock_picks
            WHERE board IS NOT NULL AND board <> ''
              AND discovery_date >= DATE_FORMAT(DATE_SUB(@today, INTERVAL @days DAY), '%Y-%m-%d')
              AND discovery_date <= @today
            GROUP BY board
            """, new { today = todayDate, days = lookbackDays - 1 });
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            var b = (string?)r.Board;
            if (!string.IsNullOrWhiteSpace(b)) map[b.Trim()] = (int)(long)r.Cnt;
        }
        return map;
    }
}
