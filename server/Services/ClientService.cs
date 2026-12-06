using System.Text.Json;
using XbyFund.Core.Contracts;
using XbyFund.Core.Models;
using XbyFund.Core.Security;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

public enum AuthOutcome { Ok, Unauthorized, Forbidden }

public sealed class RegisterResult
{
    public AuthOutcome Outcome { get; init; }
    public string Message { get; init; } = "";
    public RegisterResponse? Response { get; init; }
}

/// <summary>客户端注册/心跳/在线判定（需求 §2.7/§3/§4.6）。</summary>
public sealed class ClientService
{
    private readonly UserRepository _users;
    private readonly ClientRepository _clients;
    private readonly CommandRepository _commands;
    private readonly ConfigService _config;
    private readonly ClientSecretStore _secrets;
    private readonly ConnectionEventRepository _events;

    public ClientService(UserRepository users, ClientRepository clients, CommandRepository commands,
        ConfigService config, ClientSecretStore secrets, ConnectionEventRepository events)
    {
        _users = users; _clients = clients; _commands = commands; _config = config; _secrets = secrets; _events = events;
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>账户状态：active / frozen / expired / disabled。</summary>
    public static string AccountStatus(User u)
    {
        if (u.Status is "frozen" or "disabled") return u.Status;
        if (!u.Enabled) return "disabled";
        if (u.ExpireAt is { } exp && exp < DateTime.UtcNow) return "expired";
        return "active";
    }

    public async Task<RegisterResult> RegisterAsync(RegisterRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Account) || string.IsNullOrEmpty(req.TradingPassword))
            return new RegisterResult { Outcome = AuthOutcome.Unauthorized, Message = "缺少账号或交易密码" };

        var user = await _users.GetByAccountAsync(req.Account);
        if (user is null || user.Role != "customer")
            return new RegisterResult { Outcome = AuthOutcome.Unauthorized, Message = "账号不存在" };

        if (!PasswordHasher.Verify(req.TradingPassword, user.TradingPasswordHash))
            return new RegisterResult { Outcome = AuthOutcome.Unauthorized, Message = "交易密码错误" };

        var status = AccountStatus(user);
        if (status != "active")
            return new RegisterResult
            {
                Outcome = AuthOutcome.Forbidden,
                Message = $"账户状态：{status}",
                Response = new RegisterResponse { AccountStatus = status, Authorized = false, ServerTime = NowMs() }
            };

        // 复用同账户已有 client_id，否则新建
        var existing = await _clients.GetByAccountAsync(req.Account);
        var clientId = existing?.ClientId ?? "cli_" + Guid.NewGuid().ToString("N")[..16];
        var now = NowMs();

        await _clients.UpsertAsync(new Client
        {
            ClientId = clientId,
            Account = req.Account,
            Name = user.DisplayName ?? req.Account,
            ClientType = string.IsNullOrEmpty(req.ClientType) ? "autonomous" : req.ClientType,
            AccountMasked = Mask(req.Account),
            ClientVersion = req.ClientVersion,
            HostInfo = req.HostInfo,
            Authorized = existing?.Authorized ?? false,
            Status = "online",
            LastSeen = now,
            CreatedAt = existing?.CreatedAt ?? now
        });
        await _clients.EnsureDefaultConfigAsync(clientId, now);

        // 派生并缓存 HMAC 密钥（后续请求用它验签）
        _secrets.Set(clientId, HmacAuthenticator.DeriveKey(req.TradingPassword, req.Account));

        // 运行日志：注册（首次连接/重连握手）
        await _events.LogAsync(clientId, req.Account, user.DisplayName ?? req.Account, "register",
            JsonSerializer.Serialize(new
            {
                client_type = req.ClientType,
                client_version = req.ClientVersion,
                host_info = req.HostInfo,
                reconnect = existing is not null
            }), null);

        var cfg = await _config.BuildConfigDtoAsync(clientId);
        var clientRow = await _clients.GetByIdAsync(clientId);
        var authorized = (clientRow?.Authorized ?? false) && status == "active";
        if (cfg is not null) cfg.Authorized = authorized;

        return new RegisterResult
        {
            Outcome = AuthOutcome.Ok,
            Response = new RegisterResponse
            {
                ClientId = clientId,
                Authorized = authorized,
                AccountStatus = status,
                ExpireAt = user.ExpireAt is { } e ? new DateTimeOffset(e, TimeSpan.Zero).ToUnixTimeMilliseconds() : null,
                ConfigVersion = cfg?.ConfigVersion ?? 1,
                Config = cfg,
                ServerTime = now
            }
        };
    }

    public async Task<HeartbeatResponse?> HeartbeatAsync(string clientId, HeartbeatRequest req)
    {
        var client = await _clients.GetByIdAsync(clientId);
        if (client is null) return null;

        var now = NowMs();
        await _clients.UpdateHeartbeatAsync(clientId, now, req.RttMs > 0 ? req.RttMs : (long?)null);

        var user = await _users.GetByAccountAsync(client.Account);
        var status = user is null ? "disabled" : AccountStatus(user);
        var authorized = client.Authorized && status == "active";

        var cfg = await _clients.GetConfigAsync(clientId);
        var pending = await _commands.DequeuePendingAsync(clientId);

        return new HeartbeatResponse
        {
            ConfigVersion = cfg?.ConfigVersion ?? 1,
            Authorized = authorized,
            AccountStatus = status,
            ServerTime = now,
            Commands = pending.Select(p => new CommandDto
            {
                CmdId = p.CmdId,
                Type = p.Type,
                Payload = string.IsNullOrEmpty(p.Payload)
                    ? JsonDocument.Parse("{}").RootElement
                    : JsonDocument.Parse(p.Payload).RootElement
            }).ToList()
        };
    }

    private static string Mask(string account) =>
        account.Length <= 4 ? "****" : "****" + account[^4..];
}
