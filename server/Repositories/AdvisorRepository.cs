using Dapper;

namespace XbyFund.Data.Repositories;

/// <summary>投资顾问：可查看客户账户分配 + 解析为 client_id + 客户「显示名」盈利概览。
/// 顾问用户本身在 users 表(role=advisor)。纯只读，无下单能力。强隐私：只出 display_name，
/// 绝不返回 account / real_name / username。</summary>
public sealed class AdvisorRepository
{
    private readonly MySqlConnectionFactory _f;
    public AdvisorRepository(MySqlConnectionFactory f) => _f = f;

    // ---------- 客户分配（管理员设定顾问可看哪些客户）----------
    public async Task SetClientsAsync(long advisorId, IEnumerable<string> accounts, long nowMs)
    {
        var list = accounts.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct().ToList();
        await using var c = await _f.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        try
        {
            await c.ExecuteAsync("DELETE FROM advisor_clients WHERE advisor_id=@advisorId", new { advisorId }, tx);
            foreach (var a in list)
                await c.ExecuteAsync("INSERT INTO advisor_clients (advisor_id, account, created_at) VALUES (@advisorId,@a,@nowMs)",
                    new { advisorId, a, nowMs }, tx);
            await tx.CommitAsync();
        }
        catch { await tx.RollbackAsync(); throw; }
    }

    /// <summary>顾问被分配的账户列表（管理端展示用）。</summary>
    public async Task<IReadOnlyList<string>> AccountsOfAsync(long advisorId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<string>("SELECT account FROM advisor_clients WHERE advisor_id=@advisorId ORDER BY account",
            new { advisorId })).AsList();
    }

    /// <summary>删除投资顾问：清其客户分配 + 删 users 行（仅 role=advisor，防误删）。返回是否删除。</summary>
    public async Task<bool> DeleteAsync(long advisorId)
    {
        await using var c = await _f.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        try
        {
            await c.ExecuteAsync("DELETE FROM advisor_clients WHERE advisor_id=@advisorId", new { advisorId }, tx);
            var n = await c.ExecuteAsync("DELETE FROM users WHERE id=@advisorId AND role='advisor'", new { advisorId }, tx);
            await tx.CommitAsync();
            return n > 0;
        }
        catch { await tx.RollbackAsync(); throw; }
    }

    /// <summary>顾问可看账户 -> client_id 列表（用于聚合报表/持仓）。仅存在于 clients 的账户。</summary>
    public async Task<IReadOnlyList<string>> ClientIdsOfAsync(long advisorId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<string>("""
            SELECT c.client_id
            FROM advisor_clients ac
            JOIN clients c ON c.account = ac.account
            WHERE ac.advisor_id=@advisorId
            """, new { advisorId })).AsList();
    }

    /// <summary>某 client_id 是否属于该顾问的可视范围（越权防护）。</summary>
    public async Task<bool> CanViewAsync(long advisorId, string clientId)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*)
            FROM advisor_clients ac
            JOIN clients c ON c.account = ac.account
            WHERE ac.advisor_id=@advisorId AND c.client_id=@clientId
            """, new { advisorId, clientId }) > 0;
    }

    /// <summary>顾问可视客户的「显示名 + 总值 + 盈利」列表（强隐私：不含账号/真名/用户名）。
    /// 总值/盈利取各客户最近一条账户快照。</summary>
    public async Task<IReadOnlyList<ClientProfit>> ClientProfitsAsync(long advisorId)
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<ClientProfit>("""
            SELECT c.client_id                               AS ClientId,
                   COALESCE(NULLIF(u.display_name,''), '客户') AS DisplayName,
                   COALESCE(a.total_asset,0)                 AS TotalAsset,
                   COALESCE(a.pnl_total,0)                   AS PnlTotal,
                   COALESCE(a.pnl_day,0)                     AS PnlDay
            FROM advisor_clients ac
            JOIN clients c ON c.account = ac.account
            LEFT JOIN users u ON u.account = c.account
            LEFT JOIN account_snapshots a ON a.id =
                 (SELECT id FROM account_snapshots WHERE client_id=c.client_id
                  ORDER BY bar_time DESC, id DESC LIMIT 1)
            WHERE ac.advisor_id=@advisorId
            ORDER BY PnlTotal DESC
            """, new { advisorId })).AsList();
    }

    public sealed class ClientProfit
    {
        public string ClientId { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public decimal TotalAsset { get; set; }
        public decimal PnlTotal { get; set; }
        public decimal PnlDay { get; set; }
    }
}
