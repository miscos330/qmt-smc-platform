using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace XbyFund.Web.Hubs;

/// <summary>
/// 实时终端推送 Hub（复用既有 Cookie 鉴权）。
/// 仅广播轻量级主题变更通知与非敏感事件摘要，前端收到后按自身角色权限与脱敏策略拉取权威数据，
/// 杜绝客户/投顾侧持仓掩码被推送旁路。
/// </summary>
[Authorize(Policy = "AnyUser")]
public sealed class TerminalHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var user = Context.User;
        if (user?.IsInRole("admin") == true)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, "role:admin");
        }
        else if (user?.IsInRole("operator") == true)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, "role:operator");
            var uid = user.FindFirstValue("uid");
            if (!string.IsNullOrEmpty(uid))
                await Groups.AddToGroupAsync(Context.ConnectionId, $"user:{uid}");
        }
        else if (user?.IsInRole("advisor") == true)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, "role:advisor");
            var uid = user.FindFirstValue("uid");
            if (!string.IsNullOrEmpty(uid))
                await Groups.AddToGroupAsync(Context.ConnectionId, $"user:{uid}");
        }
        else
        {
            var account = user?.FindFirstValue("account");
            if (!string.IsNullOrEmpty(account))
                await Groups.AddToGroupAsync(Context.ConnectionId, $"account:{account}");
        }

        await base.OnConnectedAsync();
    }
}

public sealed record TerminalEvent(string Topic, string? ClientId, long Ts, string? Summary = null, object? Meta = null);

/// <summary>线程安全的 SignalR 广播器，内置高频心跳节流（每客户端 1 秒最多广播 1 次）。</summary>
public sealed class TerminalBroadcaster
{
    private readonly IHubContext<TerminalHub>? _hub;
    private readonly ConcurrentDictionary<string, long> _lastHeartbeat = new();

    public TerminalBroadcaster(IHubContext<TerminalHub>? hub = null) => _hub = hub;

    public void PublishAdmin(string topic, string? clientId = null, string? summary = null, object? meta = null, int throttleMs = 0)
    {
        if (_hub is null) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (throttleMs > 0)
        {
            var key = $"{topic}:{clientId ?? "*"}";
            var prev = _lastHeartbeat.GetOrAdd(key, 0L);
            if (now - prev < throttleMs) return;
            _lastHeartbeat[key] = now;
            if (_lastHeartbeat.Count > 2048) _lastHeartbeat.Clear();
        }
        var ev = new TerminalEvent(topic, clientId, now, summary, meta);
        _ = SendSafeAsync(_hub.Clients.Group("role:admin").SendAsync("terminal_event", ev));
    }

    public void PublishDataRefresh(string topic, string? clientId = null, string? account = null, string? summary = null, object? meta = null, int throttleMs = 0)
    {
        if (_hub is null) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (throttleMs > 0)
        {
            var key = $"{topic}:{clientId ?? "*"}";
            var prev = _lastHeartbeat.GetOrAdd(key, 0L);
            if (now - prev < throttleMs) return;
            _lastHeartbeat[key] = now;
            if (_lastHeartbeat.Count > 2048) _lastHeartbeat.Clear();
        }

        var adminEv = new TerminalEvent(topic, clientId, now, summary, meta);
        _ = SendSafeAsync(_hub.Clients.Group("role:admin").SendAsync("terminal_event", adminEv));

        // 客户/投顾/操作员仅收到不含任何持仓/代码细节的 topic 刷新信号
        var lightEv = new TerminalEvent(topic, null, now, null, null);
        if (!string.IsNullOrEmpty(account))
            _ = SendSafeAsync(_hub.Clients.Group($"account:{account}").SendAsync("terminal_event", lightEv));
        if (topic is "positions" or "orders" or "account")
        {
            _ = SendSafeAsync(_hub.Clients.Group("role:operator").SendAsync("terminal_event", lightEv));
            _ = SendSafeAsync(_hub.Clients.Group("role:advisor").SendAsync("terminal_event", lightEv));
        }
    }

    private static async Task SendSafeAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch { /* 断开的客户端不阻塞业务主路径 */ }
    }
}
