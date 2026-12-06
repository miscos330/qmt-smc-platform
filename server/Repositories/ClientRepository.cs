using Dapper;
using XbyFund.Core.Models;
using XbyFund.Core.Options;

namespace XbyFund.Data.Repositories;

public sealed class ClientRepository
{
    private readonly MySqlConnectionFactory _f;
    public ClientRepository(MySqlConnectionFactory f) => _f = f;

    public async Task<Client?> GetByIdAsync(string clientId)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstOrDefaultAsync<Client>(
            "SELECT * FROM clients WHERE client_id=@clientId", new { clientId });
    }

    public async Task<Client?> GetByAccountAsync(string account)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstOrDefaultAsync<Client>(
            "SELECT * FROM clients WHERE account=@account ORDER BY created_at LIMIT 1", new { account });
    }

    public async Task<IReadOnlyList<Client>> ListAsync()
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<Client>("SELECT * FROM clients ORDER BY created_at DESC")).AsList();
    }

    /// <summary>注册时建客户端行（已存在则更新元信息），返回 client_id。</summary>
    public async Task UpsertAsync(Client cl)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT INTO clients (client_id, account, name, client_type, account_masked,
                                 client_version, host_info, authorized, status, last_seen, created_at)
            VALUES (@ClientId, @Account, @Name, @ClientType, @AccountMasked,
                    @ClientVersion, @HostInfo, @Authorized, @Status, @LastSeen, @CreatedAt)
            ON DUPLICATE KEY UPDATE
                client_version=VALUES(client_version), host_info=VALUES(host_info),
                client_type=VALUES(client_type), status=VALUES(status), last_seen=VALUES(last_seen)
            """, cl);
    }

    public async Task UpdateHeartbeatAsync(string clientId, long lastSeen, long? rttMs = null)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync(
            "UPDATE clients SET last_seen=@lastSeen, status='online', " +
            "last_rtt_ms=COALESCE(@rttMs, last_rtt_ms) WHERE client_id=@clientId",
            new { clientId, lastSeen, rttMs });
    }

    public async Task SetAuthorizedAsync(string clientId, bool authorized)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE clients SET authorized=@authorized WHERE client_id=@clientId",
            new { clientId, authorized });
    }

    /// <summary>级联删除客户端及其全部数据 + 对应 customer 用户。</summary>
    public async Task DeleteCascadeAsync(string clientId, string account)
    {
        await using var c = await _f.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        try
        {
            await c.ExecuteAsync("""
                DELETE bs FROM backtest_signals bs
                INNER JOIN backtest_runs br ON bs.run_id = br.run_id
                WHERE br.client_id = @clientId
                """, new { clientId }, tx);
            foreach (var t in new[]
            {
                "positions", "orders", "account_snapshots", "scan_snapshots",
                "signals", "commands", "client_logs", "connection_events",
                "strategy_rounds", "plans", "backtest_runs"
            })
                await c.ExecuteAsync($"DELETE FROM {t} WHERE client_id=@clientId", new { clientId }, tx);
            await c.ExecuteAsync("DELETE FROM client_config WHERE client_id=@clientId", new { clientId }, tx);
            await c.ExecuteAsync("DELETE FROM user_client_map WHERE client_id=@clientId", new { clientId }, tx);
            await c.ExecuteAsync("DELETE FROM clients WHERE client_id=@clientId", new { clientId }, tx);
            if (!string.IsNullOrEmpty(account))
            {
                foreach (var t in new[] { "operator_accounts", "operator_dayt", "advisor_clients" })
                    await c.ExecuteAsync($"DELETE FROM {t} WHERE account=@account", new { account }, tx);
                await c.ExecuteAsync("DELETE FROM users WHERE account=@account AND role='customer'", new { account }, tx);
            }
            await tx.CommitAsync();
        }
        catch
        {
            try { await tx.RollbackAsync(); } catch { /* preserve original exception */ }
            throw;
        }
    }

    // ---------- client_config ----------

    public async Task<ClientConfig?> GetConfigAsync(string clientId)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstOrDefaultAsync<ClientConfig>(
            "SELECT * FROM client_config WHERE client_id=@clientId", new { clientId });
    }

    /// <summary>无配置则建默认配置行（取自 DefaultClientConfig）。</summary>
    public async Task EnsureDefaultConfigAsync(string clientId, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            INSERT IGNORE INTO client_config
                (client_id, running, capital_limit, per_stock_limit, no_order_after,
                 offline_policy, stock_pool, strategy_params, config_version, updated_at, updated_by)
            VALUES (@clientId, @running, @cap, @per, @noOrder, @offline,
                    CAST(@pool AS JSON), CAST(@params AS JSON), 1, @now, 'system')
            """, new
        {
            clientId,
            running = DefaultClientConfig.Running,
            cap = DefaultClientConfig.CapitalLimit,
            per = DefaultClientConfig.PerStockLimit,
            noOrder = DefaultClientConfig.NoOrderAfter,
            offline = DefaultClientConfig.OfflinePolicy,
            pool = DefaultClientConfig.StockPoolJson,
            @params = DefaultClientConfig.StrategyParamsJson,
            now = nowMs
        });
    }

    /// <summary>更新配置字段（仅非 null 的列），并自增 config_version。返回新版本号。</summary>
    public async Task<int> UpdateConfigAsync(string clientId, ClientConfigUpdate u, string updatedBy, long nowMs)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("""
            UPDATE client_config SET
                running         = COALESCE(@Running, running),
                capital_limit   = COALESCE(@CapitalLimit, capital_limit),
                per_stock_limit = COALESCE(@PerStockLimit, per_stock_limit),
                no_order_after  = COALESCE(@NoOrderAfter, no_order_after),
                offline_policy  = COALESCE(@OfflinePolicy, offline_policy),
                stock_pool      = COALESCE(CAST(@StockPoolJson AS JSON), stock_pool),
                strategy_params = CASE WHEN @StrategyParamsJson IS NULL THEN strategy_params
                                       ELSE JSON_MERGE_PATCH(COALESCE(strategy_params, JSON_OBJECT()),
                                                             CAST(@StrategyParamsJson AS JSON)) END,
                config_version  = config_version + 1,
                updated_at      = @nowMs,
                updated_by      = @updatedBy
            WHERE client_id=@clientId
            """, new
        {
            clientId, updatedBy, nowMs,
            u.Running, u.CapitalLimit, u.PerStockLimit, u.NoOrderAfter,
            u.OfflinePolicy, u.StockPoolJson, u.StrategyParamsJson
        });
        return await c.ExecuteScalarAsync<int>(
            "SELECT config_version FROM client_config WHERE client_id=@clientId", new { clientId });
    }

    /// <summary>所有已注册客户端的 client_id（用于「所有客户」批量配置）。</summary>
    public async Task<List<string>> AllClientIdsAsync()
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<string>("SELECT client_id FROM client_config")).AsList();
    }
}

/// <summary>配置局部更新：null 字段表示不改。</summary>
public sealed class ClientConfigUpdate
{
    public bool? Running { get; set; }
    public decimal? CapitalLimit { get; set; }
    public decimal? PerStockLimit { get; set; }
    public string? NoOrderAfter { get; set; }
    public string? OfflinePolicy { get; set; }
    public string? StockPoolJson { get; set; }
    public string? StrategyParamsJson { get; set; }
}
