using Dapper;
using XbyFund.Core.Models;

namespace XbyFund.Data.Repositories;

public sealed class UserRepository
{
    private readonly MySqlConnectionFactory _f;
    public UserRepository(MySqlConnectionFactory f) => _f = f;

    public async Task<User?> GetByUsernameAsync(string username)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstOrDefaultAsync<User>(
            "SELECT * FROM users WHERE username=@username", new { username });
    }

    public async Task<User?> GetByAccountAsync(string account)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstOrDefaultAsync<User>(
            "SELECT * FROM users WHERE account=@account", new { account });
    }

    public async Task<User?> GetByIdAsync(long id)
    {
        await using var c = await _f.OpenAsync();
        return await c.QueryFirstOrDefaultAsync<User>("SELECT * FROM users WHERE id=@id", new { id });
    }

    public async Task<IReadOnlyList<User>> ListAsync()
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync<User>("SELECT * FROM users ORDER BY id")).AsList();
    }

    public async Task<long> CreateAsync(User u)
    {
        await using var c = await _f.OpenAsync();
        return await c.ExecuteScalarAsync<long>("""
            INSERT INTO users (username, role, display_name, real_name, web_password_hash, account,
                               trading_password_hash, expire_at, status, enabled, created_at, created_by)
            VALUES (@Username, @Role, @DisplayName, @RealName, @WebPasswordHash, @Account,
                    @TradingPasswordHash, @ExpireAt, @Status, @Enabled, @CreatedAt, @CreatedBy);
            SELECT LAST_INSERT_ID();
            """, u);
    }

    public async Task SetStatusAsync(long id, string status)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE users SET status=@status WHERE id=@id", new { id, status });
    }

    public async Task SetExpireAsync(long id, DateTime? expireAt)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE users SET expire_at=@expireAt WHERE id=@id", new { id, expireAt });
    }

    public async Task SetWebPasswordAsync(long id, string hash)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE users SET web_password_hash=@hash WHERE id=@id", new { id, hash });
    }

    public async Task SetTradingPasswordAsync(long id, string hash)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE users SET trading_password_hash=@hash WHERE id=@id", new { id, hash });
    }

    public async Task SetDisplayNameAsync(long id, string? displayName)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE users SET display_name=@displayName WHERE id=@id", new { id, displayName });
    }

    public async Task SetRealNameAsync(long id, string? realName)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE users SET real_name=@realName WHERE id=@id", new { id, realName });
    }

    public async Task SetMaskHoldingsAsync(long id, bool mask)
    {
        await using var c = await _f.OpenAsync();
        await c.ExecuteAsync("UPDATE users SET mask_holdings=@m WHERE id=@id", new { id, m = mask ? 1 : 0 });
    }

    /// <summary>客户列表（管理）：含姓名/账号/状态/到期/持仓掩码 + 关联 client_id。</summary>
    public async Task<IReadOnlyList<dynamic>> ListCustomersAsync()
    {
        await using var c = await _f.OpenAsync();
        return (await c.QueryAsync("""
            SELECT u.id, u.username, u.display_name, u.real_name, u.account, u.status, u.expire_at,
                   u.mask_holdings, u.created_at,
                   (SELECT client_id FROM clients cl WHERE cl.account=u.account ORDER BY created_at LIMIT 1) AS client_id
            FROM users u WHERE u.role='customer' ORDER BY u.id DESC
            """)).AsList();
    }
}
