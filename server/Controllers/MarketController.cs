using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using XbyFund.Data.Repositories;
using XbyFund.Data.Services;

namespace XbyFund.Web.Controllers;

/// <summary>K 线与 SMC/ICT 结构查询控制器（严格遵循角色权限与持仓掩码）。</summary>
[ApiController]
[Route("api/web/market")]
[Authorize(Policy = "AnyUser")]
[EnableRateLimiting("web")]
public sealed class MarketController : ControllerBase
{
    private readonly MarketBarsService _bars;
    private readonly ReadRepository _read;
    private readonly PlanRepository _plans;
    private readonly UserRepository _users;
    private readonly OperatorRepository _operators;
    private readonly BacktestRepository _backtest;

    public MarketController(
        MarketBarsService bars,
        ReadRepository read,
        PlanRepository plans,
        UserRepository users,
        OperatorRepository operators,
        BacktestRepository backtest)
    {
        _bars = bars;
        _read = read;
        _plans = plans;
        _users = users;
        _operators = operators;
        _backtest = backtest;
    }

    private bool IsAdmin => User.IsInRole("admin");
    private long? Uid => long.TryParse(User.FindFirstValue("uid"), out var v) ? v : null;

    [HttpGet("overview")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Overview(string? clientId = null)
    {
        var rows = await _read.SignalHistoryAsync(string.IsNullOrWhiteSpace(clientId) ? null : clientId, "000001.SH", 60);
        dynamic? trend = null;
        dynamic? buyGate = null;
        foreach (var r in rows)
        {
            var d = (IDictionary<string, object?>)r;
            var act = d["action"]?.ToString() ?? "";
            if (trend is null && act is "mkt_bull" or "mkt_bear") trend = r;
            if (buyGate is null && act is "mkt_buyable" or "mkt_wait") buyGate = r;
            if (trend is not null && buyGate is not null) break;
        }
        return Ok(new
        {
            ok = true,
            symbol = "000001.SH",
            trend = trend is null ? null : new { action = (string?)((IDictionary<string, object?>)trend)["action"], bar_time = ((IDictionary<string, object?>)trend)["bar_time"] },
            buy_gate = buyGate is null ? null : new { action = (string?)((IDictionary<string, object?>)buyGate)["action"], bar_time = ((IDictionary<string, object?>)buyGate)["bar_time"] }
        });
    }

    [HttpGet("bars")]
    public async Task<IActionResult> Bars(
        [FromQuery] string symbol,
        [FromQuery] string period = "60m",
        [FromQuery] int limit = 240,
        [FromQuery] string? clientId = null,
        [FromQuery] string? backtestRunId = null,
        [FromQuery] bool force = false,
        CancellationToken ct = default)
    {
        var norm = MarketBarsService.NormalizeSymbol(symbol);
        if (string.IsNullOrEmpty(norm))
            return BadRequest(new { ok = false, msg = "无效的标的代码" });

        // 严格防脱敏旁路：投顾视图与开启持仓掩码的客户禁止查看个股 K 线
        if (User.IsInRole("advisor"))
            return StatusCode(403, new { ok = false, msg = "投顾脱敏视图不支持个股 K 线查询" });

        string? effectiveClient = IsAdmin && !string.IsNullOrWhiteSpace(clientId) ? clientId.Trim() : null;
        if (!IsAdmin)
        {
            if (User.IsInRole("operator"))
            {
                var uid = Uid ?? 0;
                var allowed = await _operators.AccountsOfAsync(uid);
                bool found = false;
                foreach (var acct in allowed)
                {
                    var crows = await _read.ClientRowsAsync(acct);
                    var cid = crows.Select(r => (string?)((IDictionary<string, object?>)r)["client_id"]).FirstOrDefault();
                    if (string.IsNullOrEmpty(cid)) continue;
                    var pos = await _read.PositionsAsync(cid);
                    if (pos.Any(p => string.Equals(((IDictionary<string, object?>)p)["symbol"]?.ToString(), norm, StringComparison.OrdinalIgnoreCase)))
                    {
                        effectiveClient = cid;
                        found = true;
                        break;
                    }
                }
                if (!found && norm != "000001.SH")
                    return StatusCode(403, new { ok = false, msg = "仅可查看所辖账户当前持仓标的" });
            }
            else
            {
                if (Uid is { } u)
                {
                    var usr = await _users.GetByIdAsync(u);
                    if (usr?.MaskHoldings == true)
                        return StatusCode(403, new { ok = false, msg = "当前账户已开启持仓掩码" });
                }
                var acct = User.FindFirstValue("account") ?? "";
                var crows = await _read.ClientRowsAsync(acct);
                effectiveClient = crows.Select(r => (string?)((IDictionary<string, object?>)r)["client_id"]).FirstOrDefault();
            }
        }

        var payload = await _bars.GetBarsAsync(norm, period, limit, effectiveClient, force, ct);

        // 附加该标的在数据库中的信号、成交、计划任务及指定回测标记
        object signals = Array.Empty<object>();
        object orders = Array.Empty<object>();
        object plans = Array.Empty<object>();
        object btSignals = Array.Empty<object>();

        if (IsAdmin)
        {
            signals = await _read.SignalHistoryAsync(effectiveClient, norm, 200);
            orders = await _read.OrdersSearchAsync(effectiveClient, null, null, norm, "all", 150);
            var allPlans = await _plans.ListAsync(effectiveClient, includeDone: false, limit: 200);
            plans = allPlans.Where(p => string.Equals(((IDictionary<string, object?>)p)["symbol"]?.ToString(), norm, StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(backtestRunId))
            {
                var run = await _backtest.GetRunAsync(backtestRunId.Trim());
                if (run != null)
                    btSignals = await _backtest.GetSignalsAsync(backtestRunId.Trim());
            }
        }
        else if (!string.IsNullOrEmpty(effectiveClient))
        {
            orders = await _read.OrdersSearchAsync(effectiveClient, null, null, norm, "all", 100);
        }

        return Ok(new
        {
            ok = payload.Ok,
            symbol = payload.Symbol,
            name = payload.Name,
            period = payload.Period,
            source = payload.Source,
            source_client = payload.SourceClient,
            quality_status = payload.QualityStatus,
            fetched_at = payload.FetchedAt,
            msg = payload.Msg,
            bars = payload.Bars,
            structures = payload.Structures,
            obs = payload.Obs,
            fvgs = payload.Fvgs,
            liquidity_pools = payload.LiquidityPools,
            atr = payload.Atr,
            signals,
            orders,
            plans,
            backtest_signals = btSignals
        });
    }
}
