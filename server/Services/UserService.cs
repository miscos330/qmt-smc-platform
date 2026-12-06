using System.Text.Json;
using XbyFund.Core.Models;
using XbyFund.Core.Security;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

/// <summary>用户管理：Web 登录校验 + admin 新建客户/管理员 + 冻结/到期/授权（需求 §2.7）。</summary>
public sealed class UserService
{
    private readonly UserRepository _users;
    private readonly ClientRepository _clients;
    private readonly AuditRepository _audit;
    private readonly ClientSecretStore _secrets;

    public UserService(UserRepository users, ClientRepository clients, AuditRepository audit, ClientSecretStore secrets)
    {
        _users = users; _clients = clients; _audit = audit; _secrets = secrets;
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Web/WPF 登录校验：用户名 + Web 密码。成功返回用户（已启用且非禁用）。</summary>
    public async Task<User?> ValidateWebLoginAsync(string username, string password)
    {
        var u = await _users.GetByUsernameAsync(username);
        if (u is null || !u.Enabled || u.Status == "disabled") return null;
        return PasswordHasher.Verify(password, u.WebPasswordHash) ? u : null;
    }

    /// <summary>
    /// admin 新建客户用户：用户名 + 交易账号 + 交易密码 + Web 后台密码 + 到期(可空=不限)。
    /// 同时建对应 client 行与默认配置。返回新用户 id。
    /// </summary>
    public async Task<long> CreateCustomerAsync(string username, string account, string tradingPassword,
        string webPassword, DateTime? expireAt, string? displayName, string? realName, long? operatorId, string? ip,
        ClientConfigUpdate? initialConfig = null)
    {
        var now = NowMs();
        var id = await _users.CreateAsync(new User
        {
            Username = username,
            Role = "customer",
            DisplayName = displayName ?? username,
            RealName = realName,
            WebPasswordHash = PasswordHasher.Hash(webPassword),
            Account = account,
            TradingPasswordHash = PasswordHasher.Hash(tradingPassword),
            ExpireAt = expireAt,
            Status = "active",
            Enabled = true,
            CreatedAt = now,
            CreatedBy = operatorId?.ToString()
        });

        var clientId = "cli_" + Guid.NewGuid().ToString("N")[..16];
        await _clients.UpsertAsync(new Client
        {
            ClientId = clientId,
            Account = account,
            Name = displayName ?? username,
            ClientType = "autonomous",
            Authorized = false,
            Status = "offline",
            CreatedAt = now
        });
        await _clients.EnsureDefaultConfigAsync(clientId, now);
        if (initialConfig is not null)
            await _clients.UpdateConfigAsync(clientId, initialConfig, "system", now);

        await _audit.LogAsync(operatorId, clientId, "create_customer",
            JsonSerializer.Serialize(new { username, account, expire_at = expireAt }), ip);
        return id;
    }

    public async Task<long> CreateAdminAsync(string username, string webPassword, string? displayName,
        long? operatorId, string? ip)
    {
        var now = NowMs();
        var id = await _users.CreateAsync(new User
        {
            Username = username,
            Role = "admin",
            DisplayName = displayName ?? username,
            WebPasswordHash = PasswordHasher.Hash(webPassword),
            Status = "active",
            Enabled = true,
            CreatedAt = now
        });
        await _audit.LogAsync(operatorId, null, "create_admin",
            JsonSerializer.Serialize(new { username }), ip);
        return id;
    }

    /// <summary>创建日内T操作员（role=operator，无交易账户；可操作账户经 operator_accounts 分配）。</summary>
    public async Task<long> CreateOperatorAsync(string username, string webPassword, string? displayName,
        long? operatorId, string? ip)
    {
        var now = NowMs();
        var id = await _users.CreateAsync(new User
        {
            Username = username,
            Role = "operator",
            DisplayName = displayName ?? username,
            WebPasswordHash = PasswordHasher.Hash(webPassword),
            Status = "active",
            Enabled = true,
            CreatedAt = now
        });
        await _audit.LogAsync(operatorId, null, "create_operator",
            JsonSerializer.Serialize(new { username }), ip);
        return id;
    }

    /// <summary>创建投资顾问（role=advisor，无交易账户；可查看客户经 advisor_clients 分配）。只读。</summary>
    public async Task<long> CreateAdvisorAsync(string username, string webPassword, string? displayName,
        long? adminId, string? ip)
    {
        var now = NowMs();
        var id = await _users.CreateAsync(new User
        {
            Username = username,
            Role = "advisor",
            DisplayName = displayName ?? username,
            WebPasswordHash = PasswordHasher.Hash(webPassword),
            Status = "active",
            Enabled = true,
            CreatedAt = now
        });
        await _audit.LogAsync(adminId, null, "create_advisor",
            JsonSerializer.Serialize(new { username }), ip);
        return id;
    }

    /// <summary>冻结/解冻：status active ↔ frozen。冻结后客户端心跳拿到 frozen → 暂停交易。</summary>
    public async Task SetFrozenAsync(long userId, bool frozen, long? operatorId, string? ip)
    {
        await _users.SetStatusAsync(userId, frozen ? "frozen" : "active");
        await _audit.LogAsync(operatorId, null, frozen ? "freeze_client" : "unfreeze_client",
            JsonSerializer.Serialize(new { userId }), ip);
    }

    public async Task SetExpireAsync(long userId, DateTime? expireAt, long? operatorId, string? ip)
    {
        await _users.SetExpireAsync(userId, expireAt);
        await _audit.LogAsync(operatorId, null, "set_expire",
            JsonSerializer.Serialize(new { userId, expireAt }), ip);
    }

    /// <summary>删除客户：级联删客户端 + 全部上报数据 + customer 用户。</summary>
    public async Task DeleteCustomerAsync(string clientId, long? operatorId, string? ip)
    {
        var client = await _clients.GetByIdAsync(clientId);
        if (client is null) return;
        await _clients.DeleteCascadeAsync(clientId, client.Account);
        _secrets.Remove(clientId);
        await _audit.LogAsync(operatorId, clientId, "delete_customer",
            JsonSerializer.Serialize(new { clientId, account = client.Account }), ip);
    }

    /// <summary>授权/吊销下单（admin）。吊销时入 revoke 由心跳下发的逻辑在 ClientService 心跳里据 authorized 判定。</summary>
    public async Task SetAuthorizedAsync(string clientId, bool authorized, long? operatorId, string? ip)
    {
        await _clients.SetAuthorizedAsync(clientId, authorized);
        await _audit.LogAsync(operatorId, clientId, authorized ? "authorize" : "revoke_auth",
            JsonSerializer.Serialize(new { clientId, authorized }), ip);
    }
}
