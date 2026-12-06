using System.Text.Json.Serialization;
using Dapper;

namespace XbyFund.Data.Repositories;

/// <summary>单股回测（按起止日期）仓储。run_id 由服务端预建（权威可关联）；结果与实盘 signals 隔离。
/// backtest_signals 唯一键 (run_id,seq,action) 使客户端重投 / 分片重分配双投幂等。</summary>
public sealed class BacktestRepository
{
    private readonly MySqlConnectionFactory _f;
    public BacktestRepository(MySqlConnectionFactory f) => _f = f;

    public sealed class RunRow
    {
        [JsonPropertyName("run_id")] public string RunId { get; set; } = "";
        [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("start_date")] public int StartDate { get; set; }
        [JsonPropertyName("end_date")] public int EndDate { get; set; }
        [JsonPropertyName("status")] public string Status { get; set; } = "pending";
        [JsonPropertyName("client_id")] public string? ClientId { get; set; }
        [JsonPropertyName("job_id")] public string? JobId { get; set; }
        [JsonPropertyName("summary")] public string? Summary { get; set; }
        [JsonPropertyName("error")] public string? Error { get; set; }
        [JsonPropertyName("created_at")] public long CreatedAt { get; set; }
        [JsonPropertyName("updated_at")] public long UpdatedAt { get; set; }
    }

    public sealed class SigRow
    {
        [JsonPropertyName("seq")] public int Seq { get; set; }
        [JsonPropertyName("action")] public string Action { get; set; } = "";
        [JsonPropertyName("reason")] public string Reason { get; set; } = "";
        [JsonPropertyName("bar_time")] public long BarTime { get; set; }
        [JsonPropertyName("price")] public decimal? Price { get; set; }
        [JsonPropertyName("sl")] public decimal? Sl { get; set; }
        [JsonPropertyName("qty")] public int Qty { get; set; }
        [JsonPropertyName("fraction")] public decimal? Fraction { get; set; }
        [JsonPropertyName("round_pnl")] public decimal? RoundPnl { get; set; }
    }

    public async Task CreateRunAsync(string runId, string symbol, string? name, int startDate, int endDate,
        string? createdBy, string? clientId, string? jobId, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO backtest_runs
              (run_id, symbol, name, start_date, end_date, status, client_id, job_id, created_by, created_at, updated_at)
            VALUES (@runId, @symbol, @name, @startDate, @endDate, 'pending', @clientId, @jobId, @createdBy, @nowMs, @nowMs)
            ON DUPLICATE KEY UPDATE symbol=VALUES(symbol), name=VALUES(name), start_date=VALUES(start_date),
              end_date=VALUES(end_date), status='pending', client_id=VALUES(client_id), job_id=VALUES(job_id),
              error=NULL, updated_at=VALUES(updated_at)
            """, new { runId, symbol, name, startDate, endDate, createdBy, clientId, jobId, nowMs });
    }

    public async Task SetStatusAsync(string runId, string status, string? error, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync(
            "UPDATE backtest_runs SET status=@status, error=@error, updated_at=@nowMs WHERE run_id=@runId",
            new { runId, status, error, nowMs });
    }

    /// <summary>客户端回投结果：幂等 upsert 信号 + 写 summary + 置 done。</summary>
    public async Task SaveResultAsync(string runId, string? clientId, string status, string? summaryJson,
        IEnumerable<SigRow> signals, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        try
        {
            var rows = signals.Select(s => new { runId, s.Seq, s.Action, s.Reason, s.BarTime,
                s.Price, s.Sl, s.Qty, s.Fraction, s.RoundPnl }).ToList();
            if (rows.Count > 0)
                await c.ExecuteAsync("""
                    INSERT INTO backtest_signals
                      (run_id, seq, action, reason, bar_time, price, sl, qty, fraction, round_pnl)
                    VALUES (@runId, @Seq, @Action, @Reason, @BarTime, @Price, @Sl, @Qty, @Fraction, @RoundPnl)
                    ON DUPLICATE KEY UPDATE reason=VALUES(reason), bar_time=VALUES(bar_time), price=VALUES(price),
                      sl=VALUES(sl), qty=VALUES(qty), fraction=VALUES(fraction), round_pnl=VALUES(round_pnl)
                    """, rows, tx);
            await c.ExecuteAsync("""
                UPDATE backtest_runs SET status=@status, summary=CAST(@summaryJson AS JSON),
                  client_id=COALESCE(@clientId, client_id), error=NULL, updated_at=@nowMs
                WHERE run_id=@runId
                """, new { runId, status, summaryJson, clientId, nowMs }, tx);
            await tx.CommitAsync();
        }
        catch { await tx.RollbackAsync(); throw; }
    }

    public async Task<RunRow?> GetRunAsync(string runId)
    {
        await using var c = await _f.OpenAsync();
        return await c.QuerySingleOrDefaultAsync<RunRow>("""
            SELECT run_id AS RunId, symbol AS Symbol, name AS Name, start_date AS StartDate, end_date AS EndDate,
                   status AS Status, client_id AS ClientId, job_id AS JobId, summary AS Summary, error AS Error,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM backtest_runs WHERE run_id=@runId
            """, new { runId });
    }

    public async Task<IReadOnlyList<SigRow>> GetSignalsAsync(string runId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<SigRow>("""
            SELECT seq AS Seq, action AS Action, reason AS Reason, bar_time AS BarTime, price AS Price,
                   sl AS Sl, qty AS Qty, fraction AS Fraction, round_pnl AS RoundPnl
            FROM backtest_signals WHERE run_id=@runId ORDER BY seq, id
            """, new { runId })).AsList();
    }

    public async Task<IReadOnlyList<RunRow>> ListRunsAsync(int limit, string? symbol, string? jobId)
    {
        if (limit <= 0 || limit > 500) limit = 100;
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<RunRow>("""
            SELECT run_id AS RunId, symbol AS Symbol, name AS Name, start_date AS StartDate, end_date AS EndDate,
                   status AS Status, client_id AS ClientId, job_id AS JobId, summary AS Summary, error AS Error,
                   created_at AS CreatedAt, updated_at AS UpdatedAt
            FROM backtest_runs
            WHERE (@symbol IS NULL OR symbol=@symbol) AND (@jobId IS NULL OR job_id=@jobId)
            ORDER BY id DESC LIMIT @limit
            """, new { symbol, jobId, limit })).AsList();
    }
}
