using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using XbyFund.Data.Repositories;
using XbyFund.Data.Services;

namespace XbyFund.Web.Controllers;

/// <summary>多渠道 Webhook 告警配置与三方成交对账接口（仅管理员）。</summary>
[ApiController]
[Route("api/web")]
[Authorize(Policy = "AdminOnly")]
[EnableRateLimiting("web")]
public sealed class AlertsAndReconcileController : ControllerBase
{
    private readonly AlertWebhookService _alerts;
    private readonly ReadRepository _read;
    private readonly AuditRepository _audit;

    public AlertsAndReconcileController(AlertWebhookService alerts, ReadRepository read, AuditRepository audit)
    {
        _alerts = alerts;
        _read = read;
        _audit = audit;
    }

    private long? Uid => long.TryParse(User.FindFirstValue("uid"), out var v) ? v : null;
    private string? Ip => HttpContext.Connection.RemoteIpAddress?.ToString();

    [HttpGet("alerts")]
    public async Task<IActionResult> ListAlerts() => Ok(new
    {
        ok = true,
        channels = await _alerts.GetMaskedChannelsAsync(),
        history = _alerts.RecentHistory(40)
    });

    public sealed class SaveAlertsDto
    {
        public List<AlertChannelConfig> Channels { get; set; } = new();
    }

    [HttpPost("alerts")]
    public async Task<IActionResult> SaveAlerts([FromBody] SaveAlertsDto dto)
    {
        var (ok, err, count) = await _alerts.SaveChannelsAsync(dto?.Channels ?? new());
        if (!ok) return BadRequest(new { ok = false, msg = err });
        await _audit.LogAsync(Uid, null, "alerts_save", $"{{\"count\":{count}}}", Ip);
        return Ok(new { ok = true, count, channels = await _alerts.GetMaskedChannelsAsync() });
    }

    public sealed class TestAlertDto { public string? ChannelId { get; set; } }

    [HttpPost("alerts/test")]
    public async Task<IActionResult> TestAlert([FromBody] TestAlertDto? dto, CancellationToken ct)
    {
        var res = await _alerts.DispatchAsync(
            "P2",
            "连通性测试通知",
            "这是一条来自 **QMT-SMC Platform v2.0** 控制台的 Webhook 测试消息，收到即代表告警链路正常。",
            ignoreCooldown: true,
            onlyChannelId: string.IsNullOrWhiteSpace(dto?.ChannelId) ? null : dto!.ChannelId!.Trim(),
            ct: ct);
        return Ok(new { ok = true, sent = res.Count, results = res });
    }

    [HttpGet("orders/reconcile")]
    public async Task<IActionResult> Reconcile(
        string? clientId = null,
        long? from = null,
        long? to = null,
        string? symbol = null,
        int windowMin = 10)
    {
        var raw = await _read.OrdersSearchAsync(
            string.IsNullOrWhiteSpace(clientId) ? null : clientId.Trim(),
            from,
            to,
            string.IsNullOrWhiteSpace(symbol) ? null : symbol.Trim(),
            "all",
            limit: 1000);

        var items = new List<OrderReconciler.OrderLite>(raw.Count);
        foreach (var r in raw)
        {
            var d = (IDictionary<string, object?>)r;
            items.Add(new OrderReconciler.OrderLite(
                d.TryGetValue("client_id", out var cid) ? cid?.ToString() ?? "" : "",
                d.TryGetValue("client_name", out var cn) ? cn?.ToString() ?? "" : "",
                d.TryGetValue("symbol", out var sym) ? sym?.ToString() ?? "" : "",
                (d.TryGetValue("stock_name", out var sn) ? sn?.ToString() : null) ??
                (d.TryGetValue("name", out var nm) ? nm?.ToString() : null) ?? "",
                d.TryGetValue("side", out var side) ? side?.ToString() ?? "" : "",
                d.TryGetValue("origin", out var orig) ? orig?.ToString() ?? "" : "",
                d.TryGetValue("price", out var px) && px != null ? Convert.ToDouble(px) : 0.0,
                d.TryGetValue("volume", out var vol) && vol != null ? Convert.ToInt32(vol) : 0,
                d.TryGetValue("fee", out var fee) && fee != null ? Convert.ToDouble(fee) : 0.0,
                d.TryGetValue("order_time", out var ot) && ot != null ? Convert.ToInt64(ot) : 0L,
                d.TryGetValue("status", out var st) ? st?.ToString() ?? "" : "",
                d.TryGetValue("note", out var note) ? note?.ToString() ?? "" : ""));
        }

        long winMs = Math.Clamp(windowMin, 1, 240) * 60_000L;
        var report = OrderReconciler.Reconcile(items, winMs);
        return Ok(new { ok = true, report });
    }
}
