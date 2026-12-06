using Dapper;

namespace XbyFund.Data.Repositories;

/// <summary>日内T操作员：可操作账户分配、做T设置(比例)、做T回合记录与业绩。用户本身在 users 表(role=operator)。</summary>
public sealed class OperatorRepository
{
    private readonly MySqlConnectionFactory _f;
    public OperatorRepository(MySqlConnectionFactory f) => _f = f;

    // ---------- 账户分配 ----------
    public async Task SetAccountsAsync(long operatorId, IEnumerable<string> accounts, long nowMs)
    {
        var list = accounts.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct().ToList();
        await using var c = await _f.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        try
        {
            await c.ExecuteAsync("DELETE FROM operator_accounts WHERE operator_id=@operatorId", new { operatorId }, tx);
            foreach (var a in list)
                await c.ExecuteAsync("INSERT INTO operator_accounts (operator_id, account, created_at) VALUES (@operatorId,@a,@nowMs)",
                    new { operatorId, a, nowMs }, tx);
            await tx.CommitAsync();
        }
        catch { await tx.RollbackAsync(); throw; }
    }

    public async Task<IReadOnlyList<string>> AccountsOfAsync(long operatorId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<string>("SELECT account FROM operator_accounts WHERE operator_id=@operatorId ORDER BY account",
            new { operatorId })).AsList();
    }

    public async Task<bool> OwnsAccountAsync(long operatorId, string account)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM operator_accounts WHERE operator_id=@operatorId AND account=@account",
            new { operatorId, account }) > 0;
    }

    // ---------- 做T设置 ----------
    public async Task SetSettingsAsync(long operatorId, decimal daytRatio, bool enabled, long nowMs)
    {
        if (daytRatio < 0) daytRatio = 0; if (daytRatio > 100) daytRatio = 100;
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO operator_settings (operator_id, dayt_ratio, enabled, updated_at)
            VALUES (@operatorId, @daytRatio, @en, @nowMs)
            ON DUPLICATE KEY UPDATE dayt_ratio=VALUES(dayt_ratio), enabled=VALUES(enabled), updated_at=VALUES(updated_at)
            """, new { operatorId, daytRatio, en = enabled ? 1 : 0, nowMs });
    }

    public sealed class Settings { public decimal DaytRatio { get; set; } = 20m; public bool Enabled { get; set; } = true; }

    public async Task<Settings> GetSettingsAsync(long operatorId)
    {
        await using var c = await _f.OpenAsync();
        var r = await c.QuerySingleOrDefaultAsync("SELECT dayt_ratio, enabled FROM operator_settings WHERE operator_id=@operatorId",
            new { operatorId });
        if (r == null) return new Settings();
        return new Settings { DaytRatio = (decimal)r.dayt_ratio, Enabled = ((sbyte)r.enabled) != 0 };
    }

    // ---------- 做T回合 ----------
    /// <summary>该操作员+账户+股票+当天的 pending 轮（先卖未买）。</summary>
    public async Task<dynamic?> OpenRoundAsync(long operatorId, string account, string symbol, string date)
    {
        await using var c = await _f.OpenAsync();
        return await c.QuerySingleOrDefaultAsync("""
            SELECT id, symbol, sell_price, sell_qty, status FROM operator_dayt
            WHERE operator_id=@operatorId AND account=@account AND symbol=@symbol AND trade_date=@date
            ORDER BY id DESC LIMIT 1
            """, new { operatorId, account, symbol, date });
    }

    public async Task<long> InsertSellAsync(long operatorId, string account, string symbol, string? name,
        decimal sellPrice, int sellQty, string date, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        // UNIQUE(operator,account,symbol,date) 防同日重复 T卖
        await c.ExecuteAsync("""
            INSERT INTO operator_dayt (operator_id, account, symbol, name, sell_time, sell_price, sell_qty, status, trade_date, created_at)
            VALUES (@operatorId, @account, @symbol, @name, @nowMs, @sellPrice, @sellQty, 'pending', @date, @nowMs)
            """, new { operatorId, account, symbol, name, sellPrice, sellQty, date, nowMs });
        return await c.ExecuteScalarAsync<long>("SELECT LAST_INSERT_ID()");
    }

    /// <summary>完成买回：仅 pending→done 一次（幂等防双击）。返回受影响行数(1=成功,0=非pending/不存在)。</summary>
    public async Task<int> CompleteBuyAsync(long roundId, long operatorId, decimal buyPrice, decimal pnl, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteAsync("""
            UPDATE operator_dayt SET buy_time=@nowMs, buy_price=@buyPrice, pnl=@pnl, status='done'
            WHERE id=@roundId AND operator_id=@operatorId AND status='pending'
            """, new { roundId, operatorId, buyPrice, pnl, nowMs });
    }

    public async Task<dynamic?> RoundByIdAsync(long roundId)
    {
        await using var c = await _f.OpenAsync();
        return await c.QuerySingleOrDefaultAsync(
            "SELECT id, operator_id, account, symbol, sell_price, sell_qty, status, trade_date FROM operator_dayt WHERE id=@roundId",
            new { roundId });
    }

    public async Task<IReadOnlyList<dynamic>> RecordsAsync(long? operatorId, string? date, int limit = 500)
    {
        if (limit <= 0 || limit > 3000) limit = 500;
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT id, operator_id, account, symbol, name, sell_time, sell_price, sell_qty,
                   buy_time, buy_price, pnl, status, trade_date
            FROM operator_dayt
            WHERE (@operatorId IS NULL OR operator_id=@operatorId) AND (@date IS NULL OR trade_date=@date)
            ORDER BY id DESC LIMIT @limit
            """, new { operatorId, date, limit })).AsList();
    }

    /// <summary>业绩：完成回合数/成功/胜率/累计差价/收益率(Σ差价/Σ卖出额)。可限 operator/日期起。</summary>
    public async Task<dynamic> PerformanceAsync(long? operatorId, string? fromDate)
    {
        await using var c = await _f.OpenAsync();
        var r = await c.QuerySingleOrDefaultAsync("""
            SELECT COUNT(*) AS rounds,
                   SUM(CASE WHEN pnl>0 THEN 1 ELSE 0 END) AS wins,
                   COALESCE(SUM(pnl),0) AS total_pnl,
                   COALESCE(SUM(sell_price*sell_qty),0) AS notional
            FROM operator_dayt
            WHERE status='done' AND (@operatorId IS NULL OR operator_id=@operatorId)
              AND (@fromDate IS NULL OR trade_date >= @fromDate)
            """, new { operatorId, fromDate });
        var d = r as IDictionary<string, object?>;
        long rounds = d != null && d["rounds"] != null ? Convert.ToInt64(d["rounds"]) : 0L;
        long wins = d != null && d["wins"] != null ? Convert.ToInt64(d["wins"]) : 0L;
        decimal totalPnl = d != null && d["total_pnl"] != null ? Convert.ToDecimal(d["total_pnl"]) : 0m;
        decimal notional = d != null && d["notional"] != null ? Convert.ToDecimal(d["notional"]) : 0m;
        return new
        {
            rounds,
            wins,
            win_rate = rounds > 0 ? Math.Round(100.0 * wins / rounds, 2) : 0.0,
            total_pnl = Math.Round(totalPnl, 2),
            return_rate = notional > 0 ? Math.Round((double)(totalPnl / notional) * 100.0, 3) : 0.0
        };
    }
}
