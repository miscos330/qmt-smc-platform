using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using XbyFund.Core.Contracts;
using XbyFund.Core.Options;
using XbyFund.Data.Repositories;
using XbyFund.Data.Services;
using XbyFund.Web.Filters;
using XbyFund.Web.Hubs;

namespace XbyFund.Web.Controllers;

/// <summary>客户端 → 服务端 REST API（需求 §3.3）。统一 ApiEnvelope 包络。</summary>
[ApiController]
[Route("api/v1/client")]
[EnableRateLimiting("client")]
[ServiceFilter(typeof(HmacAuthFilter))]
public sealed class ClientApiController : ControllerBase
{
    private readonly ClientService _clients;
    private readonly ConfigService _config;
    private readonly IngestRepository _ingest;
    private readonly CommandRepository _commands;
    private readonly PoolValidationService _poolValidation;
    private readonly BacktestRepository _backtest;
    private readonly JobScheduler _jobs;
    private readonly ReadRepository _read;
    private readonly SettingsRepository _settingsRepo;
    private readonly ServerOptions _opt;

    private readonly PlanRepository _plans;
    private readonly RiskComplianceTracker _compliance;
    private readonly MarketBarsService _marketBars;
    private readonly TerminalBroadcaster _broadcaster;
    private readonly AlertWebhookService _alerts;

    public ClientApiController(ClientService clients, ConfigService config,
        IngestRepository ingest, CommandRepository commands, PoolValidationService poolValidation,
        BacktestRepository backtest, JobScheduler jobs, ReadRepository read,
        SettingsRepository settingsRepo, PlanRepository plans, RiskComplianceTracker compliance,
        MarketBarsService marketBars, TerminalBroadcaster broadcaster, AlertWebhookService alerts,
        IOptions<ServerOptions> opt)
    {
        _clients = clients; _config = config; _ingest = ingest; _commands = commands;
        _poolValidation = poolValidation; _backtest = backtest; _jobs = jobs;
        _read = read; _settingsRepo = settingsRepo; _plans = plans; _compliance = compliance;
        _marketBars = marketBars; _broadcaster = broadcaster; _alerts = alerts; _opt = opt.Value;
    }

    private string ClientId => HttpContext.Items[HmacAuthFilter.ClientIdItemKey] as string ?? "";
    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterRequest req)
    {
        var r = await _clients.RegisterAsync(req);
        return r.Outcome switch
        {
            AuthOutcome.Ok => Ok(ApiEnvelope<RegisterResponse>.Success(r.Response!)),
            AuthOutcome.Unauthorized => StatusCode(401, ApiEnvelope<RegisterResponse>.Fail(401, r.Message)),
            _ => StatusCode(403, new ApiEnvelope<RegisterResponse> { Ok = false, Code = 403, Msg = r.Message, Data = r.Response })
        };
    }

    [HttpPost("heartbeat")]
    public async Task<IActionResult> Heartbeat([FromBody] HeartbeatRequest req)
    {
        var resp = await _clients.HeartbeatAsync(ClientId, req);
        if (resp is null) return StatusCode(401, ApiEnvelope<HeartbeatResponse>.Fail(401, "客户端不存在，请重新注册"));
        if (req.Compliance is { } comp)
        {
            _compliance.RecordHeartbeat(ClientId, comp.OrdersToday, comp.CancelsToday,
                comp.PeakPerSec, comp.BlockedToday, comp.KillSwitched, NowMs());
            var cStatus = _compliance.Classify(comp.OrdersToday + comp.CancelsToday,
                comp.PeakPerSec, comp.OrdersToday, comp.CancelsToday, comp.KillSwitched);
            if (comp.KillSwitched || cStatus == "critical")
            {
                _alerts.FireAndForget(
                    "P0",
                    comp.KillSwitched ? $"客户端处于急停熔断 · {ClientId}" : $"程序化合规阈值告警 · {ClientId}",
                    $"当日委托 `{comp.OrdersToday}` | 撤单 `{comp.CancelsToday}` | 峰值速率 `{comp.PeakPerSec}/s` | 已拦截 `{comp.BlockedToday}`",
                    dedupKey: $"comp:{ClientId}:{(comp.KillSwitched ? "ks" : "crit")}");
            }
        }
        if (req.Protections is { } prot)
        {
            _compliance.RecordProtectionHeartbeat(ClientId, prot.GlobalLocked, prot.GlobalLockReason,
                prot.RollingDrawdownPct, prot.BlockedEntries, NowMs());
            if (prot.GlobalLocked)
            {
                _alerts.FireAndForget(
                    "P1",
                    $"策略动态熔断保护已触发 · {ClientId}",
                    $"原因：`{prot.GlobalLockReason}` | 滑窗回撤 `{prot.RollingDrawdownPct:P2}` | 近期止损 `{prot.RecentSlCount}` 次 | 已拦截开仓 `{prot.BlockedEntries}` 次（止损平仓仍正常放行）",
                    dedupKey: $"prot:{ClientId}:{prot.GlobalLockReason}:{prot.GlobalLockUntil}");
            }
        }
        _broadcaster.PublishAdmin("heartbeat", ClientId, throttleMs: 1000);
        return Ok(ApiEnvelope<HeartbeatResponse>.Success(resp));
    }

    [HttpGet("config")]
    public async Task<IActionResult> GetConfig()
    {
        var cfg = await _config.BuildConfigDtoAsync(ClientId);
        if (cfg is null) return Ok(ApiEnvelope<ConfigDto>.Fail(404, "无配置"));
        return Ok(ApiEnvelope<ConfigDto>.Success(cfg));
    }

    /// <summary>跟单：数据不足的客户端拉取「分析源(数据最新的在线客户端)」最新一根 bar 的可执行信号
    /// （未被拦截的买入 + 卖出/止损），在自己账户按本地余额/风控下单。全局开关 follow_mode_enabled 关闭时
    /// 返回 enabled=false（客户端即走本地扫描，不跟单）。分析源不含调用者自身。</summary>
    [HttpGet("follow")]
    public async Task<IActionResult> Follow()
    {
        var enabled = string.Equals(await _settingsRepo.GetAsync("follow_mode_enabled"), "true",
            StringComparison.OrdinalIgnoreCase);
        if (!enabled)
            return Ok(ApiEnvelope<object>.Success(new { enabled = false }));
        var now = NowMs();
        var timeout = Math.Max(1, _opt.HeartbeatTimeoutSec) * 1000L;
        var src = await _read.FreshestMarketClientAsync(ClientId, now, timeout);
        if (string.IsNullOrEmpty(src))
            return Ok(ApiEnvelope<object>.Success(new
            {
                enabled = true, source = (string?)null, bar = 0L,
                entries = Array.Empty<object>(), exits = Array.Empty<object>()
            }));
        var sigs = await _read.SourceFollowSignalsAsync(src);
        long bar = sigs.Count > 0 ? sigs.Max(s => s.BarTime) : 0L;
        var entries = sigs.Where(s => s.Action is "entry" or "add")
            .Select(s => new { symbol = s.Symbol, name = s.Name, price = s.Entry, sl = s.Sl }).ToList();
        var exits = sigs.Where(s => s.Action is "stop_loss" or "close")
            .Select(s => new { symbol = s.Symbol, name = s.Name, side = "sell", price = s.Entry, reason = s.Reason }).ToList();
        return Ok(ApiEnvelope<object>.Success(new { enabled = true, source = src, bar, entries, exits }));
    }

    [HttpPost("scan")]
    public async Task<IActionResult> Scan([FromBody] ScanReport r)
    {
        await _ingest.SaveScanAsync(ClientId, r, NowMs());
        return Ok(ApiEnvelope<object>.Success(new { saved = r.Scanned }));
    }

    [HttpPost("signals")]
    public async Task<IActionResult> Signals([FromBody] SignalsReport r)
    {
        await _ingest.SaveSignalsAsync(ClientId, r, NowMs());
        if (r.Signals.Count > 0)
            _broadcaster.PublishAdmin("signals", ClientId, $"上报 {r.Signals.Count} 条策略信号", new { count = r.Signals.Count }, throttleMs: 500);
        return Ok(ApiEnvelope<object>.Success(new { saved = r.Signals.Count }));
    }

    [HttpPost("positions")]
    public async Task<IActionResult> Positions([FromBody] PositionsReport r)
    {
        await _ingest.ReplacePositionsAsync(ClientId, r);
        _broadcaster.PublishDataRefresh("positions", ClientId, throttleMs: 800);
        return Ok(ApiEnvelope<object>.Success(new { saved = r.Positions.Count }));
    }

    [HttpPost("account")]
    public async Task<IActionResult> Account([FromBody] AccountReport r)
    {
        await _ingest.SaveAccountAsync(ClientId, r);
        _broadcaster.PublishDataRefresh("account", ClientId, throttleMs: 800);
        return Ok(ApiEnvelope<object>.Success(new { ok = true }));
    }

    [HttpPost("orders")]
    public async Task<IActionResult> Orders([FromBody] OrdersReport r)
    {
        var now = NowMs();
        await _ingest.UpsertOrdersAsync(ClientId, r, now);
        foreach (var o in r.Orders)
        {
            var st = (o.Status ?? "").ToLowerInvariant();
            if (st is "submitted" or "filled" or "part_filled" or "canceled" or "cancelled")
                _compliance.RecordOrderEvent(ClientId, isCancel: st is "canceled" or "cancelled", now);
            if (st == "filled")
            {
                var oid = string.IsNullOrWhiteSpace(o.OrderSysid) ? o.OrderRef : o.OrderSysid;
                var px = o.FillPrice ?? o.Price ?? 0m;
                var qty = o.FillVolume > 0 ? o.FillVolume : o.Volume;
                var dir = string.Equals(o.Side, "buy", StringComparison.OrdinalIgnoreCase) ? "买入" : "卖出";
                _alerts.FireAndForget(
                    "P1",
                    $"成交回报 · {dir} {o.Symbol}",
                    $"客户端：`{ClientId}` | 标的：`{o.Symbol}` {o.Name ?? ""} | 方向：**{dir}** | 成交价：`{px:F2}` | 数量：`{qty}` | 手续费：`{o.Fee:F2}`",
                    dedupKey: $"fill:{ClientId}:{oid}");
            }
        }
        if (r.Orders.Count > 0)
            _broadcaster.PublishDataRefresh("orders", ClientId, summary: $"成交/委托更新 {r.Orders.Count} 笔", meta: new { count = r.Orders.Count });
        return Ok(ApiEnvelope<object>.Success(new { saved = r.Orders.Count }));
    }

    /// <summary>续220：客户端镜像计划任务状态（新建/成交/取消）。</summary>
    [HttpPost("plans")]
    public async Task<IActionResult> Plans([FromBody] PlansReport r)
    {
        var n = await _plans.UpsertFromClientAsync(ClientId, r, NowMs());
        _broadcaster.PublishAdmin("plans", ClientId, throttleMs: 800);
        return Ok(ApiEnvelope<object>.Success(new { saved = n }));
    }

    /// <summary>客户端按需回投 OHLCV K 线与 SMC/ICT 结构坐标（响应 fetch_bars 指令）。</summary>
    [HttpPost("bars")]
    public IActionResult Bars([FromBody] ClientBarsReport r)
    {
        var matched = _marketBars.CompleteClientRequest(ClientId, r);
        return Ok(ApiEnvelope<object>.Success(new { matched, count = r.Bars?.Count ?? 0 }));
    }

    [HttpPost("logs")]
    public async Task<IActionResult> Logs([FromBody] LogsReport r)
    {
        await _ingest.SaveLogsAsync(ClientId, r);
        if (r.Logs.Count > 0)
            _broadcaster.PublishAdmin("logs", ClientId, throttleMs: 1500);
        return Ok(ApiEnvelope<object>.Success(new { saved = r.Logs.Count }));
    }

    /// <summary>客户端回报股票池候选的技术验证结果（日图风控+MA5&gt;MA200）。</summary>
    [HttpPost("pool/validation")]
    public IActionResult PoolValidation([FromBody] System.Text.Json.JsonElement body)
    {
        string? batchId = body.TryGetProperty("batch_id", out var b) ? b.GetString() : null;
        System.Text.Json.Nodes.JsonNode? results = null;
        if (body.TryGetProperty("results", out var r))
            results = System.Text.Json.Nodes.JsonNode.Parse(r.GetRawText());
        _poolValidation.SetResults(batchId, results);
        return Ok(ApiEnvelope<object>.Success(new { received = true }));
    }

    /// <summary>客户端回投单股回测结果（run_id 幂等；signals 唯一键去重）。</summary>
    [HttpPost("backtest/result")]
    public async Task<IActionResult> BacktestResult([FromBody] BacktestResultReport r)
    {
        if (string.IsNullOrWhiteSpace(r.RunId))
            return Ok(ApiEnvelope<object>.Fail(400, "missing run_id"));
        var now = NowMs();
        if (r.Status == "failed")
        {
            await _backtest.SetStatusAsync(r.RunId, "failed", r.Error, now);
            return Ok(ApiEnvelope<object>.Success(new { received = true }));
        }
        var rows = r.Signals.Select(s => new BacktestRepository.SigRow
        {
            Seq = s.Seq, Action = s.Action, Reason = s.Reason ?? "", BarTime = s.BarTime,
            Price = s.Price, Sl = s.Sl, Qty = s.Qty, Fraction = s.Fraction, RoundPnl = s.RoundPnl
        });
        var summaryJson = r.Summary.HasValue ? r.Summary.Value.GetRawText() : null;
        await _backtest.SaveResultAsync(r.RunId, ClientId, "done", summaryJson, rows, now);
        _broadcaster.PublishAdmin("backtest", ClientId, $"回测完成 {r.RunId}", new { run_id = r.RunId, status = "done" });
        return Ok(ApiEnvelope<object>.Success(new { saved = r.Signals.Count }));
    }

    /// <summary>分片完成回报（JobScheduler 跟踪进度/重分配）。</summary>
    [HttpPost("job/shard_done")]
    public IActionResult JobShardDone([FromBody] System.Text.Json.JsonElement body)
    {
        string jobId = body.TryGetProperty("job_id", out var j) ? j.GetString() ?? "" : "";
        string shardId = body.TryGetProperty("shard_id", out var s) ? s.GetString() ?? "" : "";
        if (!string.IsNullOrEmpty(jobId)) _jobs.MarkShardDone(jobId, shardId);
        return Ok(ApiEnvelope<object>.Success(new { received = true }));
    }

    [HttpPost("ack")]
    public async Task<IActionResult> Ack([FromBody] AckRequest r)
    {
        var now = NowMs();
        foreach (var res in r.Results)
            await _commands.AckAsync(ClientId, res.CmdId, res.Ok, res.Msg, now);
        if (r.Results.Count > 0)
            _broadcaster.PublishAdmin("command_ack", ClientId, $"指令回执 {r.Results.Count} 条", new { count = r.Results.Count });
        return Ok(ApiEnvelope<object>.Success(new { acked = r.Results.Count }));
    }
}
