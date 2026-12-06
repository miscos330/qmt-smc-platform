using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using XbyFund.Core.Options;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

/// <summary>
/// 后台连接监控：周期性扫描各客户端 last_seen，按心跳超时判定在线/离线，
/// 检测「在线↔离线」翻转并写入 connection_events（connect / disconnect）。
/// 首次观测仅建立基线（不记事件，避免重启刷屏）；初次连接由 register 事件覆盖。
/// </summary>
public sealed class ClientConnectionMonitor : BackgroundService
{
    private readonly ClientRepository _clients;
    private readonly ConnectionEventRepository _events;
    private readonly long _timeoutMs;
    private readonly ILogger<ClientConnectionMonitor> _log;
    private readonly XbyFund.Web.Hubs.TerminalBroadcaster? _broadcaster;
    private readonly AlertWebhookService? _alerts;

    // client_id -> 上次观测到的在线状态（true=在线）。null 不在表示尚未基线。
    private readonly Dictionary<string, bool> _state = new();

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    public ClientConnectionMonitor(ClientRepository clients, ConnectionEventRepository events,
        IOptions<ServerOptions> opt, ILogger<ClientConnectionMonitor> log,
        XbyFund.Web.Hubs.TerminalBroadcaster? broadcaster = null,
        AlertWebhookService? alerts = null)
    {
        _clients = clients;
        _events = events;
        _timeoutMs = Math.Max(1, opt.Value.HeartbeatTimeoutSec) * 1000L;
        _log = log;
        _broadcaster = broadcaster;
        _alerts = alerts;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 启动稍等，待数据库初始化完成
        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await SweepAsync(); }
            catch (Exception ex) { _log.LogWarning(ex, "连接监控扫描异常"); }
            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task SweepAsync()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var clients = await _clients.ListAsync();
        foreach (var c in clients)
        {
            if (c.Status == "disabled") continue;
            var online = c.LastSeen is { } ls && (now - ls) <= _timeoutMs;

            if (!_state.TryGetValue(c.ClientId, out var prev))
            {
                _state[c.ClientId] = online;   // 基线，不记事件
                continue;
            }
            if (prev == online) continue;

            _state[c.ClientId] = online;
            var ev = online ? "connect" : "disconnect";
            var detail = online
                ? "{\"reason\":\"heartbeat_resumed\"}"
                : $"{{\"reason\":\"heartbeat_timeout\",\"timeout_sec\":{_timeoutMs / 1000}}}";
            await _events.LogAsync(c.ClientId, c.Account, c.Name, ev, detail, null);
            var label = c.Name ?? c.Account ?? c.ClientId;
            _broadcaster?.PublishAdmin("connection", c.ClientId,
                $"{label} {(online ? "已上线" : "心跳超时离线")}",
                new { status = ev, account = c.Account });
            _alerts?.FireAndForget(
                online ? "P2" : "P1",
                online ? $"客户端恢复上线 · {label}" : $"客户端心跳超时离线 · {label}",
                online
                    ? $"账户 `{c.Account ?? c.ClientId}` 心跳已恢复正常。"
                    : $"账户 `{c.Account ?? c.ClientId}` 已超过 {_timeoutMs / 1000} 秒未上报心跳，请检查 QMT 进程与网络。",
                dedupKey: $"conn:{c.ClientId}:{ev}");
            _log.LogInformation("客户端 {Client} {Event}", c.ClientId, ev);
        }
    }
}
