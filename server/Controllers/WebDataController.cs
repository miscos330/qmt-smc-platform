using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using XbyFund.Core.Options;
using XbyFund.Core.Security;
using XbyFund.Data;
using XbyFund.Data.Repositories;
using XbyFund.Data.Services;

namespace XbyFund.Web.Controllers;

/// <summary>
/// Web 前端 JSON：customer 只读自己账户；admin 全量 + 配置管理（改池/限额/启停/授权/冻结/建客户）。
/// 纯展示结果数据，不含、不暴露任何策略买卖逻辑（需求 §2.3 边界）。
/// </summary>
[ApiController]
[Route("api/web")]
[EnableRateLimiting("web")]
[Authorize(Policy = "AnyUser")]
public sealed class WebDataController : ControllerBase
{
    private readonly ReadRepository _read;
    private readonly ClientRepository _clients;
    private readonly ConfigService _config;
    private readonly UserService _users;
    private readonly ServerSettings _settings;
    private readonly SettingsRepository _settingsRepo;
    private readonly UserRepository _userRepo;
    private readonly AnnouncementRepository _ann;
    private readonly StockPickRepository _picks;
    private readonly PoolChangeLogRepository _pcl;
    private readonly SymbolResolver _resolver;
    private readonly ConnectionEventRepository _conn;
    private readonly ServerOptions _opt;
    private readonly DeepSeekService _ds;
    private readonly CommandRepository _commands;
    private readonly PoolValidationService _poolValidation;
    private readonly PoolUpdateOrchestrator _poolUpdate;
    private readonly BacktestRepository _backtest;
    private readonly ReportSummaryCache _reportCache;
    private readonly SectorRepository _sectors;
    private readonly OperatorRepository _operators;
    private readonly AdvisorRepository _advisors;
    private readonly JobScheduler _jobs;
    private readonly PlanRepository _plans;
    private readonly RiskComplianceTracker _compliance;
    public const string DefaultConfigKey = "default_config";
    public const string AutoScanKey = "auto_scan_enabled";   // 收盘后智能扫描总开关
    public const string PoolMaxKey = "pool_max_count";        // 股票池成员数量上限（0=不限）

    public WebDataController(ReadRepository read, ClientRepository clients, ConfigService config,
        UserService users, ServerSettings settings, SettingsRepository settingsRepo,
        UserRepository userRepo, AnnouncementRepository ann, SymbolResolver resolver,
        ConnectionEventRepository conn, IOptions<ServerOptions> opt, DeepSeekService ds,
        CommandRepository commands, PoolValidationService poolValidation, PoolUpdateOrchestrator poolUpdate,
        StockPickRepository picks, PoolChangeLogRepository pcl, BacktestRepository backtest,
        ReportSummaryCache reportCache, SectorRepository sectors, OperatorRepository operators,
        JobScheduler jobs, AdvisorRepository advisors, PlanRepository plans,
        RiskComplianceTracker compliance)
    {
        _read = read; _clients = clients; _config = config; _users = users;
        _settings = settings; _settingsRepo = settingsRepo; _userRepo = userRepo; _ann = ann;
        _resolver = resolver; _conn = conn; _opt = opt.Value; _ds = ds;
        _commands = commands; _poolValidation = poolValidation; _poolUpdate = poolUpdate;
        _picks = picks; _pcl = pcl; _backtest = backtest; _reportCache = reportCache; _sectors = sectors;
        _operators = operators; _jobs = jobs; _advisors = advisors; _plans = plans; _compliance = compliance;
    }

    private bool IsAdmin => User.IsInRole("admin");
    private string? MyAccount => User.FindFirstValue("account");
    private long? Uid => long.TryParse(User.FindFirstValue("uid"), out var v) ? v : null;
    private string? Ip => HttpContext.Connection.RemoteIpAddress?.ToString();

    /// <summary>校验当前用户是否可访问该 client（admin 任意；customer 仅自己账户）。</summary>
    private async Task<bool> CanAccessAsync(string clientId)
    {
        if (IsAdmin) return true;
        var row = await _read.ClientRowAsync(clientId);
        return row is not null && (string?)row.account == MyAccount;
    }

    // ---- 持仓信息掩码（admin 自身永不掩码；客户开启 mask_holdings 时隐藏代码/名称）----
    private async Task<bool> ViewerMaskAsync()
    {
        if (IsAdmin) return false;
        var acct = MyAccount;
        if (string.IsNullOrEmpty(acct)) return false;
        var u = await _userRepo.GetByAccountAsync(acct);
        return u is not null && u.MaskHoldings;
    }

    private static string MaskCode(string? s) => DataMasker.MaskCode(s);
    private static string MaskName(string? s) => DataMasker.MaskName(s);
    private static List<Dictionary<string, object?>> MaskRows(IEnumerable<dynamic> rows) => DataMasker.MaskDynamicRows(rows);

    [HttpGet("clients")]
    public async Task<IActionResult> Clients()
    {
        var rows = IsAdmin ? await _read.ClientRowsAsync() : await _read.ClientRowsAsync(MyAccount);
        return Ok(rows);
    }

    [HttpGet("summary")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Summary() => Ok(await _read.GlobalSummaryAsync());

    [HttpGet("equity")]
    public async Task<IActionResult> Equity(string clientId, long? from, long? to)
    {
        if (!await CanAccessAsync(clientId)) return Forbid();
        return Ok(await _read.AccountSeriesAsync(clientId, from, to));
    }

    [HttpGet("positions")]
    public async Task<IActionResult> Positions(string clientId)
    {
        if (!await CanAccessAsync(clientId)) return Forbid();
        var rows = await _read.PositionsAsync(clientId);
        return Ok(await ViewerMaskAsync() ? MaskRows(rows) : (object)rows);
    }

    // ---------- 续220 计划任务（持仓管理下方，按账户展示） ----------
    /// <summary>计划任务列表。clientId 空=全部账户(AdminOnly)；客户仅自己。默认活动计划，
    /// includeDone=1 时带最近完成/取消的。</summary>
    [HttpGet("plans")]
    public async Task<IActionResult> Plans(string? clientId, int includeDone = 0)
    {
        if (string.IsNullOrEmpty(clientId)) { if (!IsAdmin) return Forbid(); }
        else if (!await CanAccessAsync(clientId)) return Forbid();
        var rows = await _plans.ListAsync(string.IsNullOrEmpty(clientId) ? null : clientId, includeDone == 1);
        return Ok(await ViewerMaskAsync() ? DataMasker.MaskObject(rows) : (object)rows);
    }

    /// <summary>添加到价买卖计划：下发给该客户端，价格触及目标即成交。</summary>
    [HttpPost("plans/add")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PlanAdd([FromBody] JsonElement body)
    {
        string? clientId = body.TryGetProperty("clientId", out var ci) ? ci.GetString() : null;
        string? symbol = body.TryGetProperty("symbol", out var s) ? s.GetString()?.Trim().ToUpperInvariant() : null;
        string side = (body.TryGetProperty("side", out var sd) ? sd.GetString() : "buy") == "sell" ? "sell" : "buy";
        string trig = (body.TryGetProperty("trigger_dir", out var t) ? t.GetString() : "le") == "ge" ? "ge" : "le";
        string? name = body.TryGetProperty("name", out var n) ? n.GetString() : null;
        decimal target = 0m; int qty = 0;
        if (body.TryGetProperty("target", out var tg))
            target = tg.ValueKind == JsonValueKind.Number ? tg.GetDecimal() : (decimal.TryParse(tg.GetString(), out var tv) ? tv : 0m);
        if (body.TryGetProperty("qty", out var q))
            qty = q.ValueKind == JsonValueKind.Number ? q.GetInt32() : (int.TryParse(q.GetString(), out var qi) ? qi : 0);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(symbol) || target <= 0)
            return Ok(new { ok = false, msg = "缺少 客户/代码/目标价" });
        await _plans.AddUserPlanAsync(clientId!, symbol!, name, side, target, trig, qty,
            User.Identity?.Name ?? "admin", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Ok(new { ok = true });
    }

    [HttpPost("plans/cancel")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PlanCancel([FromBody] JsonElement body)
    {
        var planId = body.TryGetProperty("planId", out var p) ? p.GetString() : null;
        if (string.IsNullOrWhiteSpace(planId)) return Ok(new { ok = false, msg = "缺少 planId" });
        var ok = await _plans.CancelAsync(planId!, User.Identity?.Name ?? "admin", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Ok(new { ok });
    }

    [HttpPost("plans/confirm")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PlanConfirm([FromBody] JsonElement body)
    {
        var planId = body.TryGetProperty("planId", out var p) ? p.GetString() : null;
        if (string.IsNullOrWhiteSpace(planId)) return Ok(new { ok = false, msg = "缺少 planId" });
        var ok = await _plans.ConfirmAsync(planId!, User.Identity?.Name ?? "admin", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Ok(new { ok });
    }

    /// <summary>分析持仓：把当前持仓(代码/名称/成本价/持仓量/持仓天数/开仓日期)写入 {cli_dir}\持仓情况.txt(覆盖)，
    /// 并触发本机 deepcode「分析持仓」技能(自行生成 PDF)。仅写文件+激活命令，不验证 deepcode 输出。</summary>
    [HttpPost("positions/analyze")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> AnalyzePositions(string? clientId)
    {
        try
        {
            static string GS(IDictionary<string, object> d, string k) => d.TryGetValue(k, out var v) && v != null ? v.ToString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(clientId))
            {
                var cs = await _read.ClientRowsAsync();
                clientId = cs.Select(r => GS((IDictionary<string, object>)r, "client_id")).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            }
            if (string.IsNullOrWhiteSpace(clientId)) return Ok(new { ok = false, msg = "无客户端" });
            var rows = await _read.PositionsAsync(clientId);
            var sb = new StringBuilder();
            sb.Append('﻿');   // UTF-8 BOM
            sb.Append("代码,名称,成本价,持仓量,持仓天数,开仓日期\r\n");
            int n = 0;
            var today = DateTime.Now.Date;
            foreach (var r in rows)
            {
                var d = (IDictionary<string, object>)r;
                if (!int.TryParse(GS(d, "volume"), out var vol) || vol <= 0) continue;
                string sym = GS(d, "symbol"), name = GS(d, "name"), od = GS(d, "open_date"), cost = GS(d, "avg_cost");
                string days = "";
                if (od.Length == 8 && DateTime.TryParseExact(od, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var bd))
                    days = ((int)(today - bd.Date).TotalDays).ToString();
                sb.Append(sym).Append(',').Append(name).Append(',').Append(cost).Append(',').Append(vol).Append(',').Append(days).Append(',').Append(od).Append("\r\n");
                n++;
            }
            if (n == 0) return Ok(new { ok = false, msg = "当前无持仓" });
            var (ok, msg) = await _ds.AnalyzePositionsAsync(sb.ToString());
            return Ok(new { ok, msg, count = n });
        }
        catch (Exception ex)   // 之前无 try/catch -> 异常抛 500，前端 .catch 只剩空 "失败："。现在把原因返回。
        {
            return Ok(new { ok = false, msg = "分析持仓失败: " + ex.Message });
        }
    }

    [HttpGet("orders")]
    public async Task<IActionResult> Orders(string clientId, int limit = 200)
    {
        if (!await CanAccessAsync(clientId)) return Forbid();
        var rows = await _read.OrdersAsync(clientId, limit);
        return Ok(await ViewerMaskAsync() ? MaskRows(rows) : (object)rows);
    }

    [HttpGet("scan")]
    public async Task<IActionResult> Scan(string clientId)
    {
        if (!await CanAccessAsync(clientId)) return Forbid();
        var items = await _read.LatestScanItemsAsync(clientId);
        if (await ViewerMaskAsync())
            items = DataMasker.MaskJsonString(items);
        return Content(string.IsNullOrEmpty(items) ? "[]" : items, "application/json");
    }

    /// <summary>信号历史（动作分类流）。clientId 空=全局(AdminOnly)；symbol 可选过滤。</summary>
    [HttpGet("signals")]
    public async Task<IActionResult> Signals(string? clientId, string? symbol, int limit = 300)
    {
        if (string.IsNullOrEmpty(clientId)) { if (!IsAdmin) return Forbid(); clientId = null; }
        else if (!await CanAccessAsync(clientId)) return Forbid();
        if (string.IsNullOrEmpty(symbol)) symbol = null;
        if (limit <= 0 || limit > 2000) limit = 300;
        var rows = await _read.SignalHistoryAsync(clientId, symbol, limit);
        return Ok(await ViewerMaskAsync() ? DataMasker.MaskDynamicRows(rows) : (object)rows);
    }

    public sealed class ClearSignalsDto { public string? Range { get; set; } }

    /// <summary>清除信号记录（AdminOnly）。range: all=全部 / 1m=上个月以前 / 6m=半年前以前 / 1y=一年前以前
    /// （非 all 时删除 bar_time 早于该截止日的记录，保留更近的）。</summary>
    [HttpPost("signals/clear")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ClearSignals([FromBody] ClearSignalsDto dto)
    {
        var r = (dto?.Range ?? "all").Trim().ToLowerInvariant();
        DateTime? cut = r switch
        {
            "1m" => DateTime.Now.AddMonths(-1),
            "6m" => DateTime.Now.AddMonths(-6),
            "1y" => DateTime.Now.AddYears(-1),
            _ => (DateTime?)null,   // all
        };
        long? cutoff = cut is null ? null : long.Parse(cut.Value.ToString("yyyyMMdd")) * 1000000L;
        var n = await _read.DeleteSignalsAsync(cutoff);
        return Ok(new { ok = true, deleted = n, range = r });
    }

    private sealed record DtRound(string Symbol, string Name, string Date,
        long SellTime, decimal SellPrice, long BuyTime, decimal BuyPrice,
        int Qty, decimal Spread, bool Completed, bool Success, bool Executed, string Kind);

    /// <summary>自动做T成功率统计（最近 1 年）。按 客户+代码 顺序把 dt_sell→dt_buy 配成轮次：
    /// 当日卖出后买回价更低=成功；累计差价=Σ(卖价-买价)×数量。含影子模拟（未开 auto_t 的票也记录），
    /// 供判断该股是否值得开实盘做T。clientId 空=全局(AdminOnly)。一级=整体+个股汇总，二级=个股逐轮明细。</summary>
    [HttpGet("dayt")]
    public async Task<IActionResult> DayT(string? clientId, string? kind)
    {
        if (string.IsNullOrEmpty(clientId)) { if (!IsAdmin) return Forbid(); clientId = null; }
        else if (!await CanAccessAsync(clientId)) return Forbid();
        long cutoff = DateTimeOffset.UtcNow.AddYears(-1).ToUnixTimeMilliseconds();
        var rows = await _read.DailyTRowsAsync(clientId, cutoff, DtActions(kind));

        static decimal Dec(object? v) => v == null ? 0m : Convert.ToDecimal(v);
        static long Lng(object? v) => v == null ? 0L : Convert.ToInt64(v);
        static string Str(object? v) => v?.ToString() ?? "";
        static string Ts(long ms) => ms <= 0 ? "" :
            DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm");

        var roundList = new List<DtRound>();
        foreach (var g in rows.Cast<IDictionary<string, object>>()
                              .GroupBy(r => (Str(r["client_id"]), Str(r["symbol"]), DtKindOf(Str(r["action"])))))
        {
            IDictionary<string, object>? pend = null;   // 挂起的卖出（等买回）
            void Emit(IDictionary<string, object> sell, IDictionary<string, object>? buy)
            {
                long st = Lng(sell["bar_time"]); decimal sp = Dec(sell["price"]);
                string nm = Str(sell["name"]); if (string.IsNullOrEmpty(nm) && buy != null) nm = Str(buy["name"]);
                bool done = buy != null;
                long bt = done ? Lng(buy!["bar_time"]) : 0L;
                decimal bp = done ? Dec(buy!["price"]) : 0m;
                int qty = done ? (int)Lng(buy!["qty"]) : (int)Lng(sell["qty"]);
                if (qty <= 0) qty = (int)Lng(sell["qty"]);
                decimal spread = done ? (sp - bp) : 0m;   // 每股差价 = 卖出价 − 买回价（模拟数量为虚拟值，不乘）
                bool success = done && bp < sp;
                bool exec = Lng(sell.TryGetValue("executed", out var e1) ? e1 : null) != 0
                            && (buy == null || Lng(buy.TryGetValue("executed", out var e2) ? e2 : null) != 0);
                roundList.Add(new DtRound(Str(sell["symbol"]), nm, Ts(st).Length >= 10 ? Ts(st)[..10] : "",
                    st, sp, bt, bp, qty, spread, done, success, exec, DtKindOf(Str(sell["action"]))));
            }
            foreach (var r in g)   // SQL 已按 symbol,bar_time,id 升序
            {
                var act = Str(r["action"]);
                if (act.StartsWith("dt_sell")) { if (pend != null) Emit(pend, null); pend = r; }
                else if (act.StartsWith("dt_buy")) { if (pend != null) { Emit(pend, r); pend = null; } }
            }
            if (pend != null) Emit(pend, null);
        }

        // 个股汇总
        var bySymbol = roundList.GroupBy(r => r.Symbol).Select(g =>
        {
            int completed = g.Count(r => r.Completed);
            int success = g.Count(r => r.Success);
            int open = g.Count(r => !r.Completed);
            decimal spread = g.Where(r => r.Completed).Sum(r => r.Spread);
            return new
            {
                symbol = g.Key,
                name = g.Select(r => r.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "",
                completed,
                success,
                open,
                success_rate = completed > 0 ? (double)success / completed : (double?)null,
                spread = spread,
            };
        }).OrderByDescending(s => s.completed).ThenByDescending(s => s.spread).ToList();

        int totCompleted = roundList.Count(r => r.Completed);
        int totSuccess = roundList.Count(r => r.Success);
        var summary = new
        {
            symbols = bySymbol.Count,
            completed = totCompleted,
            success = totSuccess,
            open = roundList.Count(r => !r.Completed),
            success_rate = totCompleted > 0 ? (double)totSuccess / totCompleted : (double?)null,
            total_spread = roundList.Where(r => r.Completed).Sum(r => r.Spread),
        };

        var rounds = roundList
            .OrderByDescending(r => r.SellTime)
            .Select(r => new
            {
                symbol = r.Symbol, name = r.Name, date = r.Date,
                sell_time = r.SellTime, sell_price = r.SellPrice,
                buy_time = r.BuyTime, buy_price = r.BuyPrice,
                qty = r.Qty, spread = r.Spread,
                status = r.Completed ? "completed" : "open",
                success = r.Success, executed = r.Executed, kind = r.Kind,
            }).ToList();

        var mask = await ViewerMaskAsync();
        var payload = new { summary, by_symbol = bySymbol, rounds };
        return Ok(mask ? DataMasker.MaskObject(payload) : payload);
    }

    // 做T类型 -> signals.action 集。high=高抛(先卖后买) dt_sell/dt_buy；dip=低吸(先买后卖)
    // dt_sell_dip/dt_buy_dip；空/合并=全部四种。低吸也规范化"卖在前"故用同一 sell-open/buy-close 配对。
    private static string[] DtActions(string? kind) => kind switch
    {
        "high" => new[] { "dt_sell", "dt_buy" },
        "dip"  => new[] { "dt_sell_dip", "dt_buy_dip" },
        _      => new[] { "dt_sell", "dt_buy", "dt_sell_dip", "dt_buy_dip" },
    };
    // action -> 类型键（配对必须按类型隔离，否则合并查看时高抛卖腿错配低吸买腿）。
    private static string DtKindOf(string action) => action.EndsWith("_dip") ? "dip" : "high";

    /// <summary>清空自动做T记录。body: {clientId?, kind?}。kind=high/dip 给定=只清该类型；空=全部四种全清。</summary>
    [HttpPost("dayt/clear")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> DayTClear([FromBody] JsonElement body)
    {
        string? clientId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("clientId", out var c)
            ? c.GetString() : null;
        if (string.IsNullOrWhiteSpace(clientId)) clientId = null;
        string? kind = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("kind", out var p)
            ? p.GetString() : null;
        var n = await _read.DeleteDailyTAsync(clientId, DtActions(kind == "high" || kind == "dip" ? kind : null));
        return Ok(new { ok = true, deleted = n });
    }

    /// <summary>下发「近1年做T模拟回测」命令给在线客户端。body: {clientId?, period?(1m|5m,默认1m)}。
    /// 客户端对池/持仓回放该周期1年数据产历史做T记录。回测约数十秒，完成后前端重新查询刷新。</summary>
    [HttpPost("dayt/simulate")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> DayTSimulate([FromBody] JsonElement body)
    {
        string? clientId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("clientId", out var c)
            ? c.GetString() : null;
        string? period = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("period", out var p)
            ? p.GetString() : null;
        period = period == "5m" ? "5m" : "1m";
        var rows = await _read.ClientRowsAsync();
        var targets = new List<string>();
        if (!string.IsNullOrWhiteSpace(clientId)) targets.Add(clientId!);
        else targets.AddRange(rows.Where(r => (string?)r.status == "online").Select(r => (string)r.client_id));
        if (targets.Count == 0) return Ok(new { ok = false, msg = "无在线客户端可执行模拟" });
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var payload = JsonSerializer.Serialize(new { period });
        foreach (var cid in targets)
            await _commands.EnqueueAsync(cid, "simulate_dayt", payload, User.Identity?.Name ?? "admin", ts);
        return Ok(new { ok = true, clients = targets.Count, period });
    }

    // ---------- 持仓管理：人工买入/卖出/平仓 ----------
    /// <summary>下发人工买卖指令。body: {clientId?(空=全局), symbol, side:'buy'|'sell',
    /// sizeMode:'full'|'half'|'third'|'pct'|'amount', sizeValue?}。全局: 卖出只发持有该股的客户端,
    /// 买入发所有授权客户端。客户端执行仍需 三锁齐全(实盘+授权+运行中)。动机记为「人工操作」。</summary>
    [HttpPost("manualorder")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ManualOrder([FromBody] JsonElement body)
    {
        string? G(string k) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(k, out var v) ? v.GetString() : null;
        string? clientId = G("clientId");
        var symbol = (G("symbol") ?? "").Trim().ToUpperInvariant();
        var side = (G("side") ?? "").Trim().ToLowerInvariant();
        var sizeMode = (G("sizeMode") ?? "full").Trim().ToLowerInvariant();
        double sizeValue = 0;
        if (body.TryGetProperty("sizeValue", out var sv))
        {
            if (sv.ValueKind == JsonValueKind.Number) sizeValue = sv.GetDouble();
            else if (sv.ValueKind == JsonValueKind.String) double.TryParse(sv.GetString(), out sizeValue);
        }
        if (symbol.Length == 0 || (side != "buy" && side != "sell"))
            return Ok(new { ok = false, msg = "参数缺失：symbol/side" });
        if (sizeMode is not ("full" or "half" or "third" or "pct" or "amount" or "shares")) sizeMode = "full";

        // 补全交易所后缀：WEB「手动建仓」允许只填 6 位代码（如 001399），但 QMT 行情/下单需要完整
        // 代码（001399.SZ），否则客户端取不到价 -> "no price" -> 不成交（2026-07-02 实盘踩坑）。
        // 纯按 A 股代码段离线判定（无需联网，规则确定）：SZ=0/2/3、SH=6/5/9、BJ=4/8。
        // 客户端 _with_exchange 也会再补一次（双保险）；此处补全是为了卖出时能正确匹配持有者。
        if (!symbol.Contains('.'))
        {
            var ex = GuessExchange(symbol);
            if (ex == null)
                return Ok(new { ok = false, msg = $"无法识别代码 {symbol} 的交易所，请填写完整代码（如 {symbol}.SZ / {symbol}.SH）" });
            symbol = symbol + "." + ex;
        }

        var targets = new List<string>();
        if (!string.IsNullOrWhiteSpace(clientId)) targets.Add(clientId!);
        else if (side == "sell") targets.AddRange(await _read.HoldersOfAsync(symbol));   // 全局卖出: 仅持有者
        else targets.AddRange((await _clients.ListAsync()).Where(c => c.Authorized).Select(c => c.ClientId));  // 全局买入: 授权端
        targets = targets.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
        if (targets.Count == 0)
            return Ok(new { ok = false, msg = side == "sell" ? "无客户端持有该股" : "无授权客户端" });

        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var payload = JsonSerializer.Serialize(new { side, symbol, size_mode = sizeMode, size_value = sizeValue, note = "manual" });
        foreach (var cid in targets)
            await _commands.EnqueueAsync(cid, "manual_order", payload, User.Identity?.Name ?? "admin", ts);
        return Ok(new { ok = true, dispatched = targets.Count, symbol, side, sizeMode });
    }

    /// <summary>按 A 股 6 位代码段推断交易所后缀（东财解析失败时的离线兜底）。
    /// SH：6*(主板)/68*(科创)/5*(基金)/9*(B股)；SZ：0*(主板)/3*(创业板)/2*(B股)；BJ：4*/8*(北交所/新三板)。</summary>
    private static string? GuessExchange(string code)
    {
        if (code.Length != 6 || !code.All(char.IsDigit)) return null;
        char h = code[0];
        return h switch
        {
            '6' or '5' or '9' => "SH",
            '0' or '2' or '3' => "SZ",
            '4' or '8' => "BJ",
            _ => null
        };
    }

    // ---------- 单股回测（按起止日期，结果独立） ----------

    /// <summary>选一个在线客户端（优先 authorized；回测账号无关，任一在线端可算）。preferred 命中即用。</summary>
    private async Task<string?> PickOnlineClientAsync(string? preferred)
    {
        string? pick = null; bool pickAuth = false;
        foreach (var r in await _read.ClientRowsAsync())
        {
            var d = (IDictionary<string, object>)r;
            if ((d.TryGetValue("status", out var st) ? st?.ToString() : null) != "online") continue;
            var id = d.TryGetValue("client_id", out var cv) ? cv?.ToString() ?? "" : "";
            if (!string.IsNullOrEmpty(preferred) && id == preferred) return id;
            var auth = d.TryGetValue("authorized", out var a) && a != null && Convert.ToInt32(a) != 0;
            if (pick == null || (auth && !pickAuth)) { pick = id; pickAuth = auth; }
        }
        return pick;
    }

    public sealed class BacktestRunDto
    {
        [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
        [JsonPropertyName("start_date")] public int StartDate { get; set; }
        [JsonPropertyName("end_date")] public int EndDate { get; set; }
        [JsonPropertyName("clientId")] public string? ClientId { get; set; }
    }

    /// <summary>发起单股回测：解析代码→建 run→选在线客户端→下发 backtest_symbol 命令。</summary>
    [HttpPost("backtest/run")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> BacktestRun([FromBody] BacktestRunDto dto)
    {
        var symbol = (dto.Symbol ?? "").Trim().ToUpperInvariant();
        if (symbol.Length == 0) return Ok(new { ok = false, msg = "缺少代码" });
        string? name = null;
        if (!symbol.Contains('.'))
        {
            var rr = await _resolver.ResolveAsync(symbol);
            if (rr.Ok) { symbol = rr.Symbol; name = rr.Name; }
            else { var ex = GuessExchange(symbol); if (ex == null) return Ok(new { ok = false, msg = $"无法识别代码 {symbol}" }); symbol += "." + ex; }
        }
        if (name == null) { try { var rr = await _resolver.ResolveAsync(symbol.Split('.')[0]); if (rr.Ok) name = rr.Name; } catch { } }
        if (dto.StartDate <= 0 || dto.EndDate <= 0 || dto.StartDate > dto.EndDate)
            return Ok(new { ok = false, msg = "起止日期无效" });

        var target = await PickOnlineClientAsync(dto.ClientId);
        if (target == null) return Ok(new { ok = false, msg = "无在线客户端" });

        var runId = "bt_" + Guid.NewGuid().ToString("N")[..16];
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await _backtest.CreateRunAsync(runId, symbol, name, dto.StartDate, dto.EndDate,
            User.Identity?.Name ?? "admin", target, null, ts);
        var payload = JsonSerializer.Serialize(new { run_id = runId, symbol, start_date = dto.StartDate, end_date = dto.EndDate });
        await _commands.EnqueueAsync(target, "backtest_symbol", payload, User.Identity?.Name ?? "admin", ts);
        return Ok(new { ok = true, run_id = runId, symbol, name, client_id = target });
    }

    /// <summary>轮询回测结果：状态 + 汇总 + 信号时间线。</summary>
    [HttpGet("backtest/result")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> BacktestResult(string runId)
    {
        if (string.IsNullOrWhiteSpace(runId)) return Ok(new { ok = false, msg = "缺少 runId" });
        var run = await _backtest.GetRunAsync(runId);
        if (run == null) return Ok(new { ok = false, msg = "未找到" });
        var sigs = (run.Status == "done") ? await _backtest.GetSignalsAsync(runId) : Array.Empty<BacktestRepository.SigRow>();
        object? summary = run.Summary == null ? null : JsonSerializer.Deserialize<object>(run.Summary);
        return Ok(new { ok = true, run, summary, signals = sigs });
    }

    /// <summary>近期回测运行列表（可按代码/任务过滤）。</summary>
    [HttpGet("backtest/runs")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> BacktestRuns(string? symbol, string? jobId, int limit = 100)
        => Ok(new { ok = true, runs = await _backtest.ListRunsAsync(limit, symbol, jobId) });

    // ---------- 多股分流回测（JobScheduler，自适应在线客户端数） ----------

    public sealed class JobBacktestDto
    {
        [JsonPropertyName("symbols")] public List<string> Symbols { get; set; } = new();
        [JsonPropertyName("start_date")] public int StartDate { get; set; }
        [JsonPropertyName("end_date")] public int EndDate { get; set; }
    }

    /// <summary>发起多股回测：按分发时在线+授权客户端数自适应切片分发。</summary>
    [HttpPost("job/backtest")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> JobBacktest([FromBody] JobBacktestDto dto)
    {
        if (dto.Symbols == null || dto.Symbols.Count == 0) return Ok(new { ok = false, msg = "缺少代码" });
        if (dto.StartDate <= 0 || dto.EndDate <= 0 || dto.StartDate > dto.EndDate) return Ok(new { ok = false, msg = "起止日期无效" });
        var (jobId, shards, msg) = await _jobs.StartBacktestAsync(dto.Symbols, dto.StartDate, dto.EndDate, User.Identity?.Name ?? "admin");
        if (string.IsNullOrEmpty(jobId)) return Ok(new { ok = false, msg = msg ?? "失败" });
        return Ok(new { ok = true, job_id = jobId, shards });
    }

    /// <summary>轮询分流任务：分片进度 + 每股 run 状态（含惰性掉线重分配）。</summary>
    [HttpGet("job/status")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> JobStatus(string jobId)
    {
        var st = await _jobs.StatusAsync(jobId);
        return st == null ? Ok(new { ok = false, msg = "未找到" }) : Ok(new { ok = true, status = st });
    }

    // ---------- 板块本地库 + 潜在板块扫描（板块定义以 DeepSeek 为准） ----------

    /// <summary>板块库：sector 指定=该板块的股票；空=所有板块概览(sectors)+全部股票(stocks)。</summary>
    [HttpGet("sectors")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Sectors(string? sector)
        => Ok(new { ok = true, sectors = await _sectors.SectorListAsync(), stocks = await _sectors.StocksAsync(sector) });

    /// <summary>潜在板块扫描记录（可按日期）。</summary>
    [HttpGet("sectorscans")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SectorScans(string? date)
        => Ok(new { ok = true, scans = await _sectors.ScansAsync(date), dates = await _sectors.ScanDatesAsync() });

    /// <summary>当日板块热度（每日选股板块重叠度）。</summary>
    [HttpGet("sectorheat")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SectorHeat(int lookback = 1)
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        var map = await _sectors.HeatMapAsync(today, lookback < 1 ? 1 : lookback);
        return Ok(new { ok = true, date = today, heat = map.OrderByDescending(k => k.Value).Select(k => new { sector = k.Key, count = k.Value }) });
    }

    // ================= 日内T操作员 =================
    // ---- 管理端（AdminOnly）：创建操作员 / 分配账户 / 做T设置 / 业绩 ----

    public sealed class CreateOperatorDto
    {
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("password")] public string Password { get; set; } = "";
        [JsonPropertyName("display_name")] public string? DisplayName { get; set; }
    }

    [HttpPost("operator/create")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> OperatorCreate([FromBody] CreateOperatorDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.Password))
            return Ok(new { ok = false, msg = "用户名/密码必填" });
        if (await _userRepo.GetByUsernameAsync(dto.Username.Trim()) != null)
            return Ok(new { ok = false, msg = "用户名已存在" });
        var id = await _users.CreateOperatorAsync(dto.Username.Trim(), dto.Password, dto.DisplayName, Uid, Ip);
        await _operators.SetSettingsAsync(id, 20m, true, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Ok(new { ok = true, operator_id = id });
    }

    /// <summary>操作员列表 + 分配账户 + 设置 + 业绩概览。</summary>
    [HttpGet("operators")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Operators()
    {
        var users = (await _userRepo.ListAsync()).Where(u => u.Role == "operator").ToList();
        var outp = new List<object>();
        foreach (var u in users)
        {
            var accts = await _operators.AccountsOfAsync(u.Id);
            var st = await _operators.GetSettingsAsync(u.Id);
            var perf = await _operators.PerformanceAsync(u.Id, null);
            outp.Add(new { operator_id = u.Id, username = u.Username, display_name = u.DisplayName,
                status = u.Status, accounts = accts, dayt_ratio = st.DaytRatio, enabled = st.Enabled, perf });
        }
        // 可分配账户 = 所有客户端账户
        var allAccts = (await _read.ClientRowsAsync()).Select(r => (string)((IDictionary<string, object>)r)["account"]).Distinct().ToList();
        return Ok(new { ok = true, operators = outp, accounts = allAccts });
    }

    public sealed class OperatorAccountsDto
    {
        [JsonPropertyName("operator_id")] public long OperatorId { get; set; }
        [JsonPropertyName("accounts")] public List<string> Accounts { get; set; } = new();
    }

    [HttpPost("operator/accounts")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> OperatorAccounts([FromBody] OperatorAccountsDto dto)
    {
        await _operators.SetAccountsAsync(dto.OperatorId, dto.Accounts, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Ok(new { ok = true });
    }

    public sealed class OperatorSettingsDto
    {
        [JsonPropertyName("operator_id")] public long OperatorId { get; set; }
        [JsonPropertyName("dayt_ratio")] public decimal DaytRatio { get; set; } = 20m;
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    }

    [HttpPost("operator/settings")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> OperatorSettings([FromBody] OperatorSettingsDto dto)
    {
        await _operators.SetSettingsAsync(dto.OperatorId, dto.DaytRatio, dto.Enabled, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Ok(new { ok = true });
    }

    [HttpGet("operator/performance")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> OperatorPerformance(long operatorId, string? from = null)
        => Ok(new { ok = true, perf = await _operators.PerformanceAsync(operatorId, from),
                    records = await _operators.RecordsAsync(operatorId, null) });

    // ---- 操作员端（OperatorOnly；仅限本人被分配账户） ----

    /// <summary>选一个在线客户端负责某账户的下单（该账户对应 client）。</summary>
    private async Task<string?> OnlineClientForAccountAsync(string account)
    {
        foreach (var r in await _read.ClientRowsAsync(account))
        {
            var d = (IDictionary<string, object>)r;
            if ((d.TryGetValue("status", out var st) ? st?.ToString() : null) == "online")
                return d.TryGetValue("client_id", out var cv) ? cv?.ToString() : null;
        }
        return null;
    }
    private static string TodayStr() => DateTime.Now.ToString("yyyy-MM-dd");

    [HttpGet("operator/me")]
    [Authorize(Policy = "OperatorOnly")]
    public async Task<IActionResult> OperatorMe()
    {
        var uid = Uid ?? 0;
        var accts = await _operators.AccountsOfAsync(uid);
        var st = await _operators.GetSettingsAsync(uid);
        var perf = await _operators.PerformanceAsync(uid, TodayStr());
        return Ok(new { ok = true, username = User.Identity?.Name, accounts = accts,
            dayt_ratio = st.DaytRatio, enabled = st.Enabled, perf });
    }

    /// <summary>某账户当前持仓（校验归属）+ 每股本轮做T状态（pending 待买回）。</summary>
    [HttpGet("operator/positions")]
    [Authorize(Policy = "OperatorOnly")]
    public async Task<IActionResult> OperatorPositions(string account)
    {
        var uid = Uid ?? 0;
        if (string.IsNullOrWhiteSpace(account) || !await _operators.OwnsAccountAsync(uid, account))
            return StatusCode(403, new { ok = false, msg = "无权操作该账户" });
        var st = await _operators.GetSettingsAsync(uid);
        var clientId = (await _read.ClientRowsAsync(account)).Select(r => (string?)((IDictionary<string, object>)r)["client_id"]).FirstOrDefault();
        var positions = clientId == null ? new List<dynamic>() : (await _read.PositionsDetailAsync(clientId)).ToList();
        var date = TodayStr();
        var outp = new List<object>();
        foreach (var p in positions)
        {
            var d = (IDictionary<string, object>)p;
            var sym = d["symbol"]?.ToString() ?? "";
            int vol = Convert.ToInt32(d["volume"] ?? 0);
            if (vol <= 0) continue;
            int canUse = Convert.ToInt32(d["can_use_volume"] ?? 0);
            var rd = await _operators.OpenRoundAsync(uid, account, sym, date) as IDictionary<string, object?>;
            var rStatus = rd != null ? rd["status"]?.ToString() : null;
            bool pending = rStatus == "pending";
            bool done = rStatus == "done";
            int sellQty = (int)(Math.Floor(canUse * (double)st.DaytRatio / 100.0 / 100.0) * 100);
            outp.Add(new { symbol = sym, name = d["name"]?.ToString(), price = d["price"], volume = vol,
                can_use_volume = canUse, ratio = st.DaytRatio, sell_qty = sellQty,
                round_id = rd != null && rd["id"] != null ? Convert.ToInt64(rd["id"]) : (long?)null,
                round_status = pending ? "pending" : (done ? "done" : ""),
                sell_price = rd != null && rd["sell_price"] != null ? Convert.ToDecimal(rd["sell_price"]) : (decimal?)null });
        }
        return Ok(new { ok = true, account, dayt_ratio = st.DaytRatio, positions = outp, client_online = clientId != null && await OnlineClientForAccountAsync(account) != null });
    }

    public sealed class OperatorSellDto
    {
        [JsonPropertyName("account")] public string Account { get; set; } = "";
        [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
    }

    [HttpPost("operator/sell")]
    [Authorize(Policy = "OperatorOnly")]
    public async Task<IActionResult> OperatorSell([FromBody] OperatorSellDto dto)
    {
        var uid = Uid ?? 0;
        var account = (dto.Account ?? "").Trim();
        var symbol = (dto.Symbol ?? "").Trim().ToUpperInvariant();
        if (!await _operators.OwnsAccountAsync(uid, account)) return StatusCode(403, new { ok = false, msg = "无权操作该账户" });
        var st = await _operators.GetSettingsAsync(uid);
        if (!st.Enabled) return Ok(new { ok = false, msg = "做T已被管理员停用" });
        var date = TodayStr();
        var existing = await _operators.OpenRoundAsync(uid, account, symbol, date);
        if (existing != null) return Ok(new { ok = false, msg = (string)existing.status == "pending" ? "该股今日已T卖，请先T买" : "该股今日已完成一轮做T" });
        var clientId = (await _read.ClientRowsAsync(account)).Select(r => (string?)((IDictionary<string, object>)r)["client_id"]).FirstOrDefault();
        if (clientId == null) return Ok(new { ok = false, msg = "账户无客户端" });
        var pos = (await _read.PositionsDetailAsync(clientId)).Select(x => (IDictionary<string, object>)x)
            .FirstOrDefault(x => (x["symbol"]?.ToString() ?? "") == symbol);
        if (pos == null) return Ok(new { ok = false, msg = "未持有该股" });
        int canUse = Convert.ToInt32(pos["can_use_volume"] ?? 0);
        decimal price = pos["price"] == null ? 0 : Convert.ToDecimal(pos["price"]);
        int qty = (int)(Math.Floor(canUse * (double)st.DaytRatio / 100.0 / 100.0) * 100);
        if (qty <= 0) return Ok(new { ok = false, msg = $"可用量不足（可用 {canUse}，比例 {st.DaytRatio}% 算得 0 股）" });
        if (await OnlineClientForAccountAsync(account) == null) return Ok(new { ok = false, msg = "账户客户端离线，无法下单" });
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rid = await _operators.InsertSellAsync(uid, account, symbol, pos["name"]?.ToString(), price, qty, date, ts);
        var payload = JsonSerializer.Serialize(new { side = "sell", symbol, size_mode = "shares", size_value = qty, note = "operator_t" });
        await _commands.EnqueueAsync(clientId, "manual_order", payload, "op:" + (User.Identity?.Name ?? ""), ts);
        return Ok(new { ok = true, round_id = rid, sell_qty = qty, sell_price = price });
    }

    public sealed class OperatorBuyDto { [JsonPropertyName("round_id")] public long RoundId { get; set; } }

    [HttpPost("operator/buy")]
    [Authorize(Policy = "OperatorOnly")]
    public async Task<IActionResult> OperatorBuy([FromBody] OperatorBuyDto dto)
    {
        var uid = Uid ?? 0;
        var rd = await _operators.RoundByIdAsync(dto.RoundId) as IDictionary<string, object?>;
        if (rd == null || rd["operator_id"] == null || Convert.ToInt64(rd["operator_id"]) != uid)
            return StatusCode(403, new { ok = false, msg = "无权或不存在" });
        if ((rd["status"]?.ToString() ?? "") != "pending")
            return Ok(new { ok = false, msg = "该轮已完成" });
        string account = rd["account"]?.ToString() ?? "";
        string symbol = rd["symbol"]?.ToString() ?? "";
        int sellQty = Convert.ToInt32(rd["sell_qty"] ?? 0);
        decimal sellPrice = Convert.ToDecimal(rd["sell_price"] ?? 0m);
        var clientId = (await _read.ClientRowsAsync(account)).Select(r => (string?)((IDictionary<string, object>)r)["client_id"]).FirstOrDefault();
        if (clientId == null) return Ok(new { ok = false, msg = "账户无客户端" });
        if (await OnlineClientForAccountAsync(account) == null) return Ok(new { ok = false, msg = "账户客户端离线，无法下单" });
        var pos = (await _read.PositionsDetailAsync(clientId)).Select(x => (IDictionary<string, object>)x)
            .FirstOrDefault(x => (x["symbol"]?.ToString() ?? "") == symbol);
        decimal buyPrice = pos != null && pos["price"] != null ? Convert.ToDecimal(pos["price"]) : sellPrice;
        decimal pnl = (sellPrice - buyPrice) * sellQty;
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var n = await _operators.CompleteBuyAsync(dto.RoundId, uid, buyPrice, pnl, ts);
        if (n == 0) return Ok(new { ok = false, msg = "该轮已被处理" });
        var payload = JsonSerializer.Serialize(new { side = "buy", symbol, size_mode = "shares", size_value = sellQty, note = "operator_t" });
        await _commands.EnqueueAsync(clientId, "manual_order", payload, "op:" + (User.Identity?.Name ?? ""), ts);
        return Ok(new { ok = true, buy_qty = sellQty, buy_price = buyPrice, pnl = Math.Round(pnl, 2), success = pnl > 0 });
    }

    [HttpGet("operator/records")]
    [Authorize(Policy = "OperatorOnly")]
    public async Task<IActionResult> OperatorRecords(string? date = null)
        => Ok(new { ok = true, records = await _operators.RecordsAsync(Uid ?? 0, date) });

    [HttpGet("operator/perf")]
    [Authorize(Policy = "OperatorOnly")]
    public async Task<IActionResult> OperatorPerf(string? from = null)
        => Ok(new { ok = true, perf = await _operators.PerformanceAsync(Uid ?? 0, from) });

    // ==================== 投资顾问（advisor）：管理端 + 顾问只读端 ====================
    // 顾问只查看被分配客户的「聚合总值/盈利 + 每客户盈利列表」与全套报表(聚合到授权范围)。
    // 强隐私：只显示客户显示名(隐藏账号/真名)、个股名称脱敏、买入价->*、不出成本价/持仓量/市值/仓位分配。

    // ---------- 管理端 ----------
    public sealed class CreateAdvisorDto
    {
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("password")] public string Password { get; set; } = "";
        [JsonPropertyName("display_name")] public string? DisplayName { get; set; }
    }

    [HttpPost("advisor/create")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> AdvisorCreate([FromBody] CreateAdvisorDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrWhiteSpace(dto.Password))
            return Ok(new { ok = false, msg = "用户名/密码必填" });
        if (await _userRepo.GetByUsernameAsync(dto.Username.Trim()) != null)
            return Ok(new { ok = false, msg = "用户名已存在" });
        var id = await _users.CreateAdvisorAsync(dto.Username.Trim(), dto.Password, dto.DisplayName, Uid, Ip);
        return Ok(new { ok = true, advisor_id = id });
    }

    /// <summary>顾问列表 + 已分配客户 + 可分配客户(显示名，隐藏账号)。</summary>
    [HttpGet("advisors")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Advisors()
    {
        var users = (await _userRepo.ListAsync()).Where(u => u.Role == "advisor").ToList();
        var outp = new List<object>();
        foreach (var u in users)
        {
            var accts = await _advisors.AccountsOfAsync(u.Id);
            outp.Add(new { advisor_id = u.Id, username = u.Username, display_name = u.DisplayName,
                status = u.Status, accounts = accts });
        }
        // 可分配客户：所有客户端账户 + 其显示名（管理端配置用；account 作为值，label 显示名）
        var rows = await _read.ClientRowsAsync();
        var clients = rows.Select(r =>
        {
            var d = (IDictionary<string, object>)r;
            return new { account = d.TryGetValue("account", out var a) ? a?.ToString() : "",
                         name = d.TryGetValue("name", out var n) ? n?.ToString() : "",
                         username = d.TryGetValue("username", out var un) ? un?.ToString() : "" };
        }).Where(x => !string.IsNullOrWhiteSpace(x.account)).ToList();
        return Ok(new { ok = true, advisors = outp, clients });
    }

    public sealed class AdvisorClientsDto
    {
        [JsonPropertyName("advisor_id")] public long AdvisorId { get; set; }
        [JsonPropertyName("accounts")] public List<string> Accounts { get; set; } = new();
    }

    [HttpPost("advisor/clients")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> AdvisorSetClients([FromBody] AdvisorClientsDto dto)
    {
        await _advisors.SetClientsAsync(dto.AdvisorId, dto.Accounts, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Ok(new { ok = true });
    }

    // ---------- 跟单（分析源自动 + 数据不足自动跟单）：管理开关 + 状态 ----------
    public const string FollowEnabledKey = "follow_mode_enabled";

    /// <summary>跟单全局开关 + 当前分析源(数据最新的在线客户端)。</summary>
    [HttpGet("follow/status")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> FollowStatus()
    {
        var enabled = string.Equals(await _settingsRepo.GetAsync(FollowEnabledKey), "true", StringComparison.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var timeout = Math.Max(1, _opt.HeartbeatTimeoutSec) * 1000L;
        var src = await _read.FreshestMarketClientAsync(null, now, timeout);
        return Ok(new { ok = true, enabled, source = src });
    }

    public sealed class FollowToggleDto { [JsonPropertyName("enabled")] public bool Enabled { get; set; } }

    [HttpPost("follow/toggle")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> FollowToggle([FromBody] FollowToggleDto dto)
    {
        await _settingsRepo.SetAsync(FollowEnabledKey, dto.Enabled ? "true" : "false");
        return Ok(new { ok = true, enabled = dto.Enabled });
    }

    public sealed class AdvisorDeleteDto { [JsonPropertyName("advisor_id")] public long AdvisorId { get; set; } }

    [HttpPost("advisor/delete")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> AdvisorDelete([FromBody] AdvisorDeleteDto dto)
    {
        var ok = await _advisors.DeleteAsync(dto.AdvisorId);
        return Ok(new { ok });
    }

    // ---------- 顾问只读端 ----------
    /// <summary>聚合可视客户 client_id（越权范围由 advisor_clients 决定）。</summary>
    private async Task<List<string>> AdvisorClientIdsAsync()
        => (await _advisors.ClientIdsOfAsync(Uid ?? 0)).ToList();

    /// <summary>首页：聚合总值/当日盈亏/累计盈亏 + 每客户(显示名)盈利列表。隐藏账号/真名。</summary>
    [HttpGet("advisor/me")]
    [Authorize(Policy = "AdvisorOnly")]
    public async Task<IActionResult> AdvisorMe()
    {
        var uid = Uid ?? 0;
        var profits = await _advisors.ClientProfitsAsync(uid);
        var agg = new
        {
            total_asset = profits.Sum(p => p.TotalAsset),
            pnl_total = profits.Sum(p => p.PnlTotal),
            pnl_day = profits.Sum(p => p.PnlDay),
            client_count = profits.Count
        };
        var clients = profits.Select(p => new
        {
            display_name = p.DisplayName, total_asset = p.TotalAsset, pnl_total = p.PnlTotal, pnl_day = p.PnlDay
        });
        return Ok(new { ok = true, username = User.Identity?.Name, aggregate = agg, clients });
    }

    /// <summary>报表汇总（聚合到授权客户；胜率/夏普/回撤/总收益等，无成本/持仓明细，安全）。</summary>
    [HttpGet("advisor/summary")]
    [Authorize(Policy = "AdvisorOnly")]
    public async Task<IActionResult> AdvisorSummary()
    {
        var ids = await AdvisorClientIdsAsync();
        if (ids.Count == 0) return Ok(ReportService.Summary(new List<ReportOrderRow>(), new List<ReportNavDay>(), new List<ReportPositionRow>()));
        var orders = new List<ReportOrderRow>();
        var pos = new List<ReportPositionRow>();
        var navByDay = new SortedDictionary<string, ReportNavDay>(StringComparer.Ordinal);
        foreach (var cid in ids)
        {
            orders.AddRange(await _read.OrdersForReportAsync(cid));
            pos.AddRange(await _read.ReportPositionsAsync(cid));
            foreach (var n in await _read.DailyNavAsync(cid))
            {
                if (!navByDay.TryGetValue(n.Day, out var acc)) navByDay[n.Day] = acc = new ReportNavDay { Day = n.Day };
                acc.TotalAsset += n.TotalAsset; acc.PnlDay += n.PnlDay; acc.PnlTotal += n.PnlTotal;
            }
        }
        var posMerged = pos.GroupBy(p => p.Symbol)
            .Select(g => new ReportPositionRow { Symbol = g.Key, Name = g.First().Name, Pnl = g.Sum(x => x.Pnl ?? 0) }).ToList();
        return Ok(ReportService.Summary(orders, navByDay.Values.ToList(), posMerged));
    }

    /// <summary>个股历史盈亏（聚合；个股名称脱敏）。只出盈亏，不含成本/数量。</summary>
    [HttpGet("advisor/symbols")]
    [Authorize(Policy = "AdvisorOnly")]
    public async Task<IActionResult> AdvisorSymbols()
    {
        var ids = await AdvisorClientIdsAsync();
        var orders = new List<ReportOrderRow>();
        var pos = new List<ReportPositionRow>();
        var names = new Dictionary<string, string>();
        foreach (var cid in ids)
        {
            orders.AddRange(await _read.OrdersForReportAsync(cid));
            pos.AddRange(await _read.ReportPositionsAsync(cid));
            foreach (var kv in await _read.SymbolNamesAsync(cid)) names[kv.Key] = kv.Value;
        }
        var posMerged = pos.GroupBy(p => p.Symbol)
            .Select(g => new ReportPositionRow { Symbol = g.Key, Name = g.First().Name, Pnl = g.Sum(x => x.Pnl ?? 0) }).ToList();
        var per = ReportService.PerSymbol(orders, posMerged, names);
        // 脱敏：代码/名称打码，保留盈亏字段
        var masked = per.Select(s => new
        {
            symbol = MaskCode(s.Symbol), name = MaskName(s.Name), round_trips = s.RoundTrips, win = s.Win,
            win_rate = s.WinRate, realized_pnl = s.RealizedPnl, unrealized_pnl = s.UnrealizedPnl, total_pnl = s.TotalPnl
        });
        return Ok(masked);
    }

    /// <summary>持仓（聚合，脱敏股票 + 浮动盈亏）。隐藏成本价/数量/市值/仓位占比。</summary>
    [HttpGet("advisor/positions")]
    [Authorize(Policy = "AdvisorOnly")]
    public async Task<IActionResult> AdvisorPositions()
    {
        var ids = await AdvisorClientIdsAsync();
        var pos = new List<ReportPositionRow>();
        foreach (var cid in ids) pos.AddRange(await _read.ReportPositionsAsync(cid));
        var rows = pos.GroupBy(p => p.Symbol)
            .Select(g => new { symbol = MaskCode(g.Key), name = MaskName(g.First().Name), pnl = g.Sum(x => x.Pnl ?? 0) })
            .OrderByDescending(x => x.pnl).ToList();
        return Ok(new { ok = true, positions = rows });
    }

    /// <summary>收益日历（聚合）。</summary>
    [HttpGet("advisor/calendar")]
    [Authorize(Policy = "AdvisorOnly")]
    public async Task<IActionResult> AdvisorCalendar(string scope = "month", int? year = null, int? month = null)
    {
        var ids = await AdvisorClientIdsAsync();
        var navByDay = new SortedDictionary<string, ReportNavDay>(StringComparer.Ordinal);
        foreach (var cid in ids)
            foreach (var n in await _read.DailyNavAsync(cid))
            {
                if (!navByDay.TryGetValue(n.Day, out var acc)) navByDay[n.Day] = acc = new ReportNavDay { Day = n.Day };
                acc.TotalAsset += n.TotalAsset; acc.PnlDay += n.PnlDay; acc.PnlTotal += n.PnlTotal;
            }
        return Ok(ReportService.Calendar(navByDay.Values.ToList(), scope, year, month));
    }

    /// <summary>净值曲线（聚合总资产/累计盈亏，按日）。无逐笔成交(不泄露买入价/标的)。</summary>
    [HttpGet("advisor/equity")]
    [Authorize(Policy = "AdvisorOnly")]
    public async Task<IActionResult> AdvisorEquity()
    {
        var ids = await AdvisorClientIdsAsync();
        var navByDay = new SortedDictionary<string, ReportNavDay>(StringComparer.Ordinal);
        foreach (var cid in ids)
            foreach (var n in await _read.DailyNavAsync(cid))
            {
                if (!navByDay.TryGetValue(n.Day, out var acc)) navByDay[n.Day] = acc = new ReportNavDay { Day = n.Day };
                acc.TotalAsset += n.TotalAsset; acc.PnlDay += n.PnlDay; acc.PnlTotal += n.PnlTotal;
            }
        var series = navByDay.Values.Select(n => new { day = n.Day, total_asset = n.TotalAsset, pnl_total = n.PnlTotal });
        return Ok(new { ok = true, series });
    }

    /// <summary>「允许加仓」开关：置全局池中该股 auto_add(不存在则新建条目)。推送到所有客户端。</summary>
    [HttpPost("pooladd")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PoolAllowAdd([FromBody] JsonElement body)
    {
        var symbol = (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("symbol", out var s) ? s.GetString() : null)?.Trim().ToUpperInvariant();
        var allow = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("allow", out var a) && (a.ValueKind == JsonValueKind.True || (a.ValueKind == JsonValueKind.String && a.GetString() == "true"));
        if (string.IsNullOrWhiteSpace(symbol)) return Ok(new { ok = false, msg = "缺少 symbol" });
        var pool = await _config.GetGlobalPoolAsync();
        var entry = pool.FirstOrDefault(e => string.Equals(e.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            string? nm = (body.TryGetProperty("name", out var n) ? n.GetString() : null);
            entry = new XbyFund.Core.Contracts.PoolEntry { Symbol = symbol!, Name = nm, Keep = false, Source = "manual" };
            pool.Add(entry);
        }
        entry.AutoAdd = allow;
        await _config.SetGlobalPoolAsync(JsonSerializer.Serialize(pool), User.Identity?.Name ?? "admin", Uid, Ip);
        return Ok(new { ok = true, symbol, allow = entry.AutoAdd });
    }

    /// <summary>设置全局池中该股权重 0~9(不存在则新建条目)。权重是全局值；持仓面板可改、
    /// 推送到所有客户端。权重9=盘前竞价涨停价保成交，权重低=池满时优先被淘汰/换股。</summary>
    [HttpPost("poolweight")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PoolSetWeight([FromBody] JsonElement body)
    {
        var symbol = (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("symbol", out var s) ? s.GetString() : null)?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(symbol)) return Ok(new { ok = false, msg = "缺少 symbol" });
        int weight = 5;
        if (body.TryGetProperty("weight", out var w))
        {
            if (w.ValueKind == JsonValueKind.Number) weight = w.GetInt32();
            else if (w.ValueKind == JsonValueKind.String && int.TryParse(w.GetString(), out var wi)) weight = wi;
        }
        if (weight < 0) weight = 0; if (weight > 9) weight = 9;
        var pool = await _config.GetGlobalPoolAsync();
        var entry = pool.FirstOrDefault(e => string.Equals(e.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            string? nm = (body.TryGetProperty("name", out var n) ? n.GetString() : null);
            entry = new XbyFund.Core.Contracts.PoolEntry { Symbol = symbol!, Name = nm, Keep = false, Source = "manual" };
            pool.Add(entry);
        }
        entry.Weight = weight;
        await _config.SetGlobalPoolAsync(JsonSerializer.Serialize(pool), User.Identity?.Name ?? "admin", Uid, Ip);
        return Ok(new { ok = true, symbol, weight = entry.Weight });
    }

    /// <summary>「允许接管止损」开关：置全局池中该股 takeover_stop(不存在则新建条目)。开启后人工持仓
    /// 遇卖出/止损信号即使水下也止损离场。推送到所有客户端。</summary>
    [HttpPost("pooltakeover")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PoolTakeover([FromBody] JsonElement body)
    {
        var symbol = (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("symbol", out var s) ? s.GetString() : null)?.Trim().ToUpperInvariant();
        var on = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("on", out var a) && (a.ValueKind == JsonValueKind.True || (a.ValueKind == JsonValueKind.String && a.GetString() == "true"));
        if (string.IsNullOrWhiteSpace(symbol)) return Ok(new { ok = false, msg = "缺少 symbol" });
        var pool = await _config.GetGlobalPoolAsync();
        var entry = pool.FirstOrDefault(e => string.Equals(e.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            string? nm = (body.TryGetProperty("name", out var n) ? n.GetString() : null);
            entry = new XbyFund.Core.Contracts.PoolEntry { Symbol = symbol!, Name = nm, Keep = false, Source = "manual" };
            pool.Add(entry);
        }
        entry.TakeoverStop = on;
        await _config.SetGlobalPoolAsync(JsonSerializer.Serialize(pool), User.Identity?.Name ?? "admin", Uid, Ip);
        return Ok(new { ok = true, symbol, on = entry.TakeoverStop });
    }

    // ---------- admin 配置管理（写） ----------

    [HttpGet("clientconfig")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetClientConfig(string clientId)
    {
        var cfg = await _clients.GetConfigAsync(clientId);
        if (cfg is null) return NotFound(new { ok = false, msg = "无配置" });
        object pool, sp;
        try { pool = JsonSerializer.Deserialize<object>(string.IsNullOrWhiteSpace(cfg.StockPool) ? "[]" : cfg.StockPool!)!; }
        catch { pool = Array.Empty<object>(); }
        try { sp = JsonSerializer.Deserialize<object>(string.IsNullOrWhiteSpace(cfg.StrategyParams) ? "{}" : cfg.StrategyParams!)!; }
        catch { sp = new { }; }
        return Ok(new
        {
            ok = true,
            running = cfg.Running,
            capital_limit = cfg.CapitalLimit,
            per_stock_limit = cfg.PerStockLimit,
            no_order_after = cfg.NoOrderAfter,
            offline_policy = cfg.OfflinePolicy,
            config_version = cfg.ConfigVersion,
            stock_pool = pool,
            strategy_params = sp
        });
    }

    public sealed class SaveConfigDto
    {
        public string ClientId { get; set; } = "";
        public bool Running { get; set; }
        public decimal CapitalLimit { get; set; }
        public decimal PerStockLimit { get; set; }
        public string NoOrderAfter { get; set; } = "14:55";
        public string OfflinePolicy { get; set; } = "keep_until_close";
        public JsonElement StockPool { get; set; }       // 数组 of PoolEntry
        public JsonElement StrategyParams { get; set; }  // 资金与风控等(部分键，服务端合并)
    }

    [HttpPost("saveconfig")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SaveConfig([FromBody] SaveConfigDto dto)
    {
        var update = new ClientConfigUpdate
        {
            Running = dto.Running,
            CapitalLimit = dto.CapitalLimit,
            PerStockLimit = dto.PerStockLimit,
            NoOrderAfter = dto.NoOrderAfter,
            OfflinePolicy = dto.OfflinePolicy,
            // 股票池已解耦为全局池 + 单客户覆盖（见 /api/web/pool 与 /api/web/clientpool），此处不再处理
            StrategyParamsJson = dto.StrategyParams.ValueKind == JsonValueKind.Object ? dto.StrategyParams.GetRawText() : null
        };
        var ver = await _config.ApplyUpdateAsync(dto.ClientId, update, User.Identity?.Name ?? "admin", Uid, Ip);
        return Ok(new { ok = true, config_version = ver });
    }

    /// <summary>「所有客户」：把同一份风控/策略配置批量应用到全部已注册客户端（不含 running，逐客户保留授权状态）。</summary>
    [HttpPost("saveconfig/all")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SaveConfigAll([FromBody] SaveConfigDto dto)
    {
        var update = new ClientConfigUpdate
        {
            CapitalLimit = dto.CapitalLimit,
            NoOrderAfter = dto.NoOrderAfter,
            OfflinePolicy = dto.OfflinePolicy,
            StrategyParamsJson = dto.StrategyParams.ValueKind == JsonValueKind.Object ? dto.StrategyParams.GetRawText() : null
        };
        var count = await _config.ApplyUpdateAllAsync(update, User.Identity?.Name ?? "admin", Uid, Ip);
        return Ok(new { ok = true, count });
    }

    /// <summary>按代码解析股票名称 + 校验（东财）。code 接受 600519 / 600519.SH / sh600519。</summary>
    [HttpGet("resolvesymbol")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ResolveSymbol(string code)
    {
        var r = await _resolver.ResolveAsync(code ?? "");
        return Ok(new { ok = r.Ok, symbol = r.Symbol, name = r.Name, msg = r.Msg });
    }

    // ---------- DeepSeek 配置 + 测试（仅 admin；Key 掩码不回显明文） ----------

    private static string Mask(string? v) =>
        string.IsNullOrEmpty(v) ? "" : (v!.Length <= 8 ? "****" : v[..4] + "****" + v[^4..]);

    /// <summary>读取 DeepSeek 设置（Key 掩码）。</summary>
    [HttpGet("deepseek")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetDeepSeek()
    {
        async Task<string> G(string k, string d) => (await _settingsRepo.GetAsync(k)) is { Length: > 0 } v ? v : d;
        var key = await G("deepseek_api_key", DeepSeekService.DefaultKey);
        return Ok(new
        {
            api_key_masked = Mask(key),
            has_key = !string.IsNullOrEmpty(key),
            base_url = await G("deepseek_base_url", DeepSeekService.DefaultBaseUrl),
            model = await G("deepseek_model", DeepSeekService.DefaultModel),
            web_search = (await G("deepseek_web_search", "true")) == "true",
            deep_thinking = (await G("deepseek_deep_thinking", "true")) == "true",
            temperature = await G("deepseek_temperature", DeepSeekService.DefaultTemperature.ToString()),
            timeout_sec = await G("deepseek_timeout_sec", DeepSeekService.DefaultTimeoutSec.ToString()),
            extra_body = await G("deepseek_extra_body", ""),
            models = new[] { "deepseek-v4-pro", "deepseek-v4-flash", "deepseek-chat", "deepseek-reasoner" },
            // CLI 联网模式（命令模板仅限本机 appsettings 配置，Web 只读展示）
            cli_runner_enabled = _ds.IsCliRunnerEnabled,
            mode = await G("deepseek_mode", DeepSeekService.DefaultMode),
            cli_dir = await G("deepseek_cli_dir", DeepSeekService.DefaultCliDir),
            cli_command = string.IsNullOrWhiteSpace(_opt.CliCommandTemplate) ? "(仅限本机 appsettings 配置)" : _opt.CliCommandTemplate,
            cli_timeout_sec = await G("deepseek_cli_timeout_sec", DeepSeekService.DefaultCliTimeoutSec.ToString()),
            cli_discover_prompt = await G("deepseek_cli_discover_prompt", DeepSeekService.DefaultCliDiscoverPrompt),
            cli_cull_prompt = await G("deepseek_cli_cull_prompt", DeepSeekService.DefaultCliCullPrompt)
        });
    }

    /// <summary>保存 DeepSeek 设置。api_key 为空/掩码则不覆盖原 Key。</summary>
    [HttpPost("deepseek")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SaveDeepSeek([FromBody] JsonElement b)
    {
        string? Str(string k) => b.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;
        async Task Set(string k, string? v) { if (v != null) await _settingsRepo.SetAsync(k, v); }

        var key = Str("api_key");
        if (!string.IsNullOrWhiteSpace(key) && !key!.Contains("****"))   // 含掩码=未修改，不覆盖
            await _settingsRepo.SetAsync("deepseek_api_key", key.Trim());
        await Set("deepseek_base_url", Str("base_url"));
        await Set("deepseek_model", Str("model"));
        await Set("deepseek_web_search", Str("web_search"));
        await Set("deepseek_deep_thinking", Str("deep_thinking"));
        await Set("deepseek_temperature", Str("temperature"));
        await Set("deepseek_timeout_sec", Str("timeout_sec"));
        await Set("deepseek_extra_body", Str("extra_body"));
        var reqMode = Str("mode");
        if (string.Equals(reqMode, "cli", StringComparison.OrdinalIgnoreCase) && !_ds.IsCliRunnerEnabled)
            return BadRequest(new { ok = false, msg = "服务端未开启 EnableCliRunner，禁止通过 Web 启用 CLI 模式" });
        await Set("deepseek_mode", reqMode);
        await Set("deepseek_cli_dir", Str("cli_dir"));
        // 安全修复：禁止通过 Web HTTP 修改 cli_command，防 XSS/CSRF 升级为宿主机 RCE
        await Set("deepseek_cli_timeout_sec", Str("cli_timeout_sec"));
        await Set("deepseek_cli_discover_prompt", Str("cli_discover_prompt"));
        await Set("deepseek_cli_cull_prompt", Str("cli_cull_prompt"));
        return Ok(new { ok = true });
    }

    /// <summary>更新股票池测试：用 {date}(默认今日) 跑发现对话，返回模型/解析代码/完整原文(供日志查看)。</summary>
    [HttpPost("deepseek/test")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> TestDeepSeek(string? date)
    {
        var d = string.IsNullOrWhiteSpace(date) ? DateTime.Now.ToString("yyyy-MM-dd") : date!;
        try
        {
            // CLI 模式：deepcode 可能思考很久 -> 异步任务，立即返回 job_id，前端轮询
            if (await _ds.IsCliModeAsync())
            {
                // CLI 模式：触发 deepcode 的 daily-stock-screener 技能，读 "{date}股票扫描结果.txt"
                var prompt = await _ds.BuildCliDiscoverPromptAsync(d);
                var jobId = await _ds.StartCliJobAsync("更新股票池", d, prompt, DeepSeekService.JobParse.Codes,
                    DeepSeekService.SkillResultFileName(d));
                return Ok(new { ok = true, async = true, job_id = jobId, date = d });
            }
            var r = await _ds.DiscoverAsync(d);
            return Ok(new { ok = r.Ok, async = false, model = r.Model, date = d, codes = r.Codes, count = r.Codes.Count, msg = r.Msg, raw = r.Raw ?? "" });
        }
        catch (Exception ex)
        {
            return Ok(new { ok = false, model = "", date = d, codes = Array.Empty<string>(), count = 0, msg = "异常:" + ex.Message, raw = ex.ToString() });
        }
    }

    /// <summary>验证单只股票：DeepSeek 买入等级打分(0~10)，返回分数 + 完整原文(供日志查看)。</summary>
    [HttpPost("deepseek/score")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ScoreStock(string code)
    {
        var norm = DeepSeekService.NormalizeCode(code ?? "") ?? (code ?? "");
        try
        {
            if (await _ds.IsCliModeAsync())
            {
                var prompt = await _ds.BuildScorePromptAsync(norm);
                var jobId = await _ds.StartCliJobAsync("单股打分", norm, prompt, DeepSeekService.JobParse.Score);
                return Ok(new { ok = true, async = true, job_id = jobId, code = norm });
            }
            var r = await _ds.ScoreAsync(norm);
            return Ok(new { ok = r.Ok, async = false, model = r.Model, code = norm, score = r.Score, has_score = r.HasScore, msg = r.Msg, raw = r.Raw ?? "" });
        }
        catch (Exception ex)
        {
            return Ok(new { ok = false, model = "", code = norm, score = 0.0, has_score = false, msg = "异常:" + ex.Message, raw = ex.ToString() });
        }
    }

    /// <summary>查询异步任务(CLI 模式)状态/结果。</summary>
    [HttpGet("deepseek/job")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult DeepSeekJob(string id)
    {
        var j = _ds.GetJob(id);
        if (j is null) return Ok(new { ok = false, msg = "无此任务(可能已重启清空)" });
        return Ok(new
        {
            ok = true,
            done = j.Status != "running",
            status = j.Status,
            job_ok = j.Ok,
            model = j.Model, kind = j.Kind, input = j.Input,
            codes = j.Codes, count = j.Codes.Count,
            score = j.Score, has_score = j.HasScore,
            msg = j.Msg, raw = j.Raw ?? ""
        });
    }

    /// <summary>本机 CLI 回调：同时校验回环 IP 与进程级随机 NotifyToken（防 X-Forwarded-For 伪造）。</summary>
    [HttpPost("deepseek/job/notify")]
    [AllowAnonymous]
    public async Task<IActionResult> DeepSeekJobNotify(string? id)
    {
        var ip = HttpContext.Connection.RemoteIpAddress;
        if (ip is null || !System.Net.IPAddress.IsLoopback(ip))
            return StatusCode(403, new { ok = false, msg = "仅限本机回调" });
        var hdrToken = Request.Headers["X-Notify-Token"].FirstOrDefault();
        if (string.IsNullOrEmpty(hdrToken))
        {
            var auth = Request.Headers.Authorization.FirstOrDefault() ?? "";
            if (auth.StartsWith("Bearer ", StringComparison.Ordinal)) hdrToken = auth[7..];
        }
        if (!_ds.VerifyNotifyToken(hdrToken))
            return StatusCode(401, new { ok = false, msg = "invalid_notify_token" });
        var ok = await _ds.FinalizeJobNowAsync(id);
        return Ok(new { ok });
    }

    /// <summary>DeepSeek 调用记录（最新在前，内存保留，WEB/WPF 共用）。</summary>
    [HttpGet("deepseek/calls")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult DeepSeekCalls(int? n)
        => Ok(new { ok = true, calls = _ds.RecentCalls(n ?? 50).Select(c => new {
            ts = c.Ts, kind = c.Kind, input = c.Input, model = c.Model, ok = c.Ok, summary = c.Summary, raw = c.Raw }) });

    /// <summary>把一只代码加入全局股票池(默认 keep=true 人工锁定；已存在则跳过)。</summary>
    [HttpPost("pool/add")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PoolAdd(string code)
    {
        var norm = DeepSeekService.NormalizeCode(code ?? "");
        if (norm == null) return Ok(new { ok = false, msg = "代码无效" });
        var json = await _config.GetGlobalPoolJsonAsync();
        System.Text.Json.Nodes.JsonArray arr;
        try { arr = System.Text.Json.Nodes.JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json)!.AsArray(); }
        catch { arr = new(); }
        foreach (var n in arr)
            if (string.Equals(n?["symbol"]?.GetValue<string>(), norm, StringComparison.OrdinalIgnoreCase))
                return Ok(new { ok = true, added = false, msg = "已在池中", count = arr.Count });
        arr.Add(new System.Text.Json.Nodes.JsonObject { ["symbol"] = norm, ["keep"] = true });
        var count = await _config.SetGlobalPoolAsync(arr.ToJsonString(), User.Identity?.Name ?? "admin", Uid, Ip);
        return Ok(new { ok = true, added = true, count });
    }

    // ---------- 股票池候选「客户端技术验证」回合（不落库，内存编排） ----------

    /// <summary>下发候选代码给某在线客户端做日图风控+MA5&gt;MA200 验证。body: {codes:[], clientId?}。</summary>
    [HttpPost("pool/validate")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PoolValidate([FromBody] JsonElement body)
    {
        var codes = new List<string>();
        if (body.TryGetProperty("codes", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var c in cs.EnumerateArray())
            {
                var n = DeepSeekService.NormalizeCode(c.GetString() ?? "");
                if (n != null && !codes.Contains(n)) codes.Add(n);
            }
        if (codes.Count == 0) return Ok(new { ok = false, msg = "无有效候选代码" });

        // 目标客户端：指定优先，否则取第一个在线客户端
        string? clientId = body.TryGetProperty("clientId", out var cid) ? cid.GetString() : null;
        if (string.IsNullOrWhiteSpace(clientId))
        {
            var rows = await _read.ClientRowsAsync();
            clientId = rows.FirstOrDefault(r => (string?)r.status == "online")?.client_id as string;
        }
        if (string.IsNullOrWhiteSpace(clientId)) return Ok(new { ok = false, msg = "无在线客户端可执行验证" });

        var batchId = _poolValidation.SetPending(clientId!, codes);
        var payload = JsonSerializer.Serialize(new { batch_id = batchId, codes });
        await _commands.EnqueueAsync(clientId!, "validate_pool_candidates", payload,
            User.Identity?.Name ?? "admin", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return Ok(new { ok = true, batch_id = batchId, clientId, count = codes.Count });
    }

    /// <summary>查看最近一批验证：候选 + 客户端回报结果。</summary>
    [HttpGet("pool/validation")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult GetPoolValidation()
    {
        var s = _poolValidation.Get();
        return Ok(new
        {
            ok = true,
            batch_id = s.BatchId,
            clientId = s.ClientId,
            sent_ts = s.SentTs,
            result_ts = s.ResultTs,
            candidates = s.Candidates,
            results = JsonNode.Parse(string.IsNullOrWhiteSpace(s.ResultsJson) ? "[]" : s.ResultsJson)
        });
    }

    /// <summary>把验证通过(pass=true)的代码批量加入全局池(keep=true，去重)。</summary>
    [HttpPost("pool/addpassed")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PoolAddPassed()
    {
        var passed = _poolValidation.PassedCodes();
        if (passed.Count == 0) return Ok(new { ok = false, msg = "无通过项" });
        var json = await _config.GetGlobalPoolJsonAsync();
        JsonArray arr;
        try { arr = JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json)!.AsArray(); } catch { arr = new(); }
        var existing = arr.Select(n => n?["symbol"]?.GetValue<string>()).Where(x => x != null)
                          .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<string>();
        foreach (var sym in passed)
            if (!existing.Contains(sym)) { arr.Add(new JsonObject { ["symbol"] = sym, ["keep"] = true }); added.Add(sym); existing.Add(sym); }
        var count = added.Count > 0
            ? await _config.SetGlobalPoolAsync(arr.ToJsonString(), User.Identity?.Name ?? "admin", Uid, Ip)
            : arr.Count;
        return Ok(new { ok = true, added, count });
    }

    // ---------- 股票池：全局池（成员 + 默认参数，仅 admin） ----------

    /// <summary>读取全局股票池（PoolEntry 数组）。</summary>
    [HttpGet("pool")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetGlobalPool()
        => Content(await _config.GetGlobalPoolJsonAsync(), "application/json");

    public sealed class SaveGlobalPoolDto { public JsonElement StockPool { get; set; } }

    /// <summary>保存全局股票池：成员增删 + 默认参数。会让所有客户端重新拉取有效池。</summary>
    [HttpPost("pool")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SaveGlobalPool([FromBody] SaveGlobalPoolDto dto)
    {
        var json = dto.StockPool.ValueKind == JsonValueKind.Array ? dto.StockPool.GetRawText() : "[]";
        // diff old vs new pool -> 记人工增删到「入池/移除记录」(失败不影响保存)
        try
        {
            var oldPool = await _config.GetGlobalPoolAsync();
            var newPool = JsonSerializer.Deserialize<List<XbyFund.Core.Contracts.PoolEntry>>(json) ?? new();
            var oldMap = oldPool.GroupBy(e => (e.Symbol ?? "").ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
            var newMap = newPool.GroupBy(e => (e.Symbol ?? "").ToUpperInvariant()).ToDictionary(g => g.Key, g => g.First());
            var logs = new List<PoolChangeLogRepository.Entry>();
            foreach (var kv in newMap)
                if (!string.IsNullOrWhiteSpace(kv.Key) && !oldMap.ContainsKey(kv.Key))
                    logs.Add(new(kv.Key, kv.Value.Name, "manual_add", "人工添加", "manual"));
            foreach (var kv in oldMap)
                if (!string.IsNullOrWhiteSpace(kv.Key) && !newMap.ContainsKey(kv.Key))
                    logs.Add(new(kv.Key, kv.Value.Name, "manual_remove", "人工移除", "manual"));
            if (logs.Count > 0) await _pcl.InsertManyAsync(DateTime.Now.ToString("yyyy-MM-dd"), logs);
        }
        catch { /* 记录失败不阻断保存 */ }
        var count = await _config.SetGlobalPoolAsync(json, User.Identity?.Name ?? "admin", Uid, Ip);
        return Ok(new { ok = true, count });
    }

    /// <summary>导出当前全局股票池为 Excel（真正的 .xlsx，Excel 原生打开、中文不乱码）。
    /// 列：ID / 股票代码 / 股票名称 / 权重 / 权重意见(空,供人工填) / 板块 / 概念 / 入选理由 / 类型（人工 / AI）。
    /// 板块/概念/入选理由取自 stock_picks（DeepSeek 选股记录）最近一次；类型按 source（auto=AI，其余=人工）。</summary>
    [HttpGet("pool/export")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ExportPool()
    {
        var pool = await _config.GetGlobalPoolAsync();
        var info = await _picks.LatestInfoMapAsync();   // 代码 -> (板块, 概念, 理由)
        // source: auto=AI 自动选股；manual/holding/空 = 人工。
        static string TypeCn(string? src) =>
            string.Equals(src, "auto", StringComparison.OrdinalIgnoreCase) ? "AI" : "人工";

        var headers = new[] { "ID", "股票代码", "股票名称", "权重", "权重意见", "板块", "概念", "入选理由", "类型" };
        var rows = pool.Select((e, i) =>
        {
            info.TryGetValue(e.Symbol, out var d);
            return new object?[]
            {
                (double)(i + 1), e.Symbol, e.Name, (double)e.Weight, "", d.Board, d.Concept, d.Reason, TypeCn(e.Source)
            };
        });

        var bytes = XlsxWriter.Build("股票池", headers, rows);
        var fn = $"XBY_pool_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fn);
    }

    // ---------- 股票池：导入 Excel（对比变动 → 逐条确认 → 应用） ----------

    /// <summary>导入的一条变动。type: add(新增) / remove(移除) / weight(改权重)。</summary>
    public sealed class PoolImportChange
    {
        public string Type { get; set; } = "";
        public string Symbol { get; set; } = "";
        public string? Name { get; set; }
        public int OldWeight { get; set; }
        public int NewWeight { get; set; }
    }

    /// <summary>解析代码列的一格 → 规范化代码；无效返回 null。</summary>
    static string? NormSym(string? s) => DeepSeekService.NormalizeCode((s ?? "").Trim());

    /// <summary>把权重格字符串解析为 0~9 整数；空/非数字返回 null。</summary>
    static int? ParseWeight(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (!double.TryParse(s.Trim(), System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var d)) return null;
        var w = (int)Math.Round(d);
        return Math.Max(0, Math.Min(9, w));
    }

    /// <summary>把上传的 Excel 与当前全局池对比，产出「新增 / 移除 / 改权重」变动清单（不落库）。
    /// 列按表头名定位（代码/名称/权重/权重意见）；「权重意见」列=人工填写的「修改后权重」，非空即为期望的新权重，
    /// 空则回退用「权重」列值。管理员据此逐条勾选后再调 pool/import/apply 应用。</summary>
    [HttpPost("pool/import/preview")]
    [Authorize(Policy = "AdminOnly")]
    [RequestSizeLimit(32L * 1024 * 1024)]
    public async Task<IActionResult> PoolImportPreview(IFormFile? file)
    {
        if (file is null || file.Length == 0) return Ok(new { ok = false, msg = "未上传文件" });
        List<string[]> rows;
        try
        {
            using var msf = new System.IO.MemoryStream();
            await file.CopyToAsync(msf);
            rows = XlsxReader.Read(msf.ToArray());
        }
        catch (Exception ex) { return Ok(new { ok = false, msg = "解析 Excel 失败：" + ex.Message }); }
        if (rows.Count < 2) return Ok(new { ok = false, msg = "Excel 无数据行（需含表头 + 至少一行）" });

        // 表头定位列（宽松匹配；先查「意见」再查「权重」，因“权重意见”含“权重”）
        var header = rows[0];
        int Col(Func<string, bool> pred) { for (int i = 0; i < header.Length; i++) if (pred(header[i] ?? "")) return i; return -1; }
        int ciCode = Col(h => h.Contains("代码"));
        int ciName = Col(h => h.Contains("名称"));
        int ciOpin = Col(h => h.Contains("意见"));
        int ciW = -1; for (int i = 0; i < header.Length; i++) { var h = header[i] ?? ""; if (h.Contains("权重") && !h.Contains("意见")) { ciW = i; break; } }
        if (ciCode < 0) { ciCode = 1; ciName = ciName < 0 ? 2 : ciName; ciW = ciW < 0 ? 3 : ciW; ciOpin = ciOpin < 0 ? 4 : ciOpin; } // 无表头→按导出列序兜底

        // 解析 Excel → symbol -> (name, 期望权重)。期望权重 = 权重意见(非空) 否则 权重列。
        var excel = new Dictionary<string, (string? Name, int? Weight)>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<object>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            string Cell(int i) => (i >= 0 && i < row.Length) ? (row[i] ?? "").Trim() : "";
            var rawCode = Cell(ciCode);
            if (string.IsNullOrWhiteSpace(rawCode)) continue;               // 整行空跳过
            var sym = NormSym(rawCode);
            if (sym == null) { errors.Add(new { row = r + 1, code = rawCode, msg = "代码无效" }); continue; }
            if (!seen.Add(sym)) { errors.Add(new { row = r + 1, code = sym, msg = "Excel 内代码重复，已忽略后一条" }); continue; }
            var w = ParseWeight(Cell(ciOpin)) ?? ParseWeight(Cell(ciW));    // 意见列(修改后权重)优先
            excel[sym] = (Cell(ciName), w);
        }

        var pool = await _config.GetGlobalPoolAsync();
        var poolMap = pool.GroupBy(e => (e.Symbol ?? "").ToUpperInvariant())
                          .ToDictionary(g => g.Key, g => g.First());

        var changes = new List<object>();
        int addN = 0, remN = 0, wN = 0, unchanged = 0;
        // 新增 / 改权重
        foreach (var kv in excel)
        {
            var sym = kv.Key.ToUpperInvariant();
            if (!poolMap.TryGetValue(sym, out var e))
            {
                var nw = kv.Value.Weight ?? 5;
                changes.Add(new { type = "add", symbol = kv.Key, name = kv.Value.Name, oldWeight = 0, newWeight = nw });
                addN++;
            }
            else
            {
                var nw = kv.Value.Weight ?? e.Weight;
                if (nw != e.Weight)
                {
                    changes.Add(new { type = "weight", symbol = e.Symbol, name = string.IsNullOrWhiteSpace(kv.Value.Name) ? e.Name : kv.Value.Name, oldWeight = e.Weight, newWeight = nw });
                    wN++;
                }
                else unchanged++;
            }
        }
        // 移除：池里有、Excel 里没有
        foreach (var kv in poolMap)
            if (!excel.ContainsKey(kv.Key))
            {
                changes.Add(new { type = "remove", symbol = kv.Value.Symbol, name = kv.Value.Name, oldWeight = kv.Value.Weight, newWeight = 0 });
                remN++;
            }

        return Ok(new
        {
            ok = true,
            changes,
            errors,
            summary = new { add = addN, remove = remN, weight = wN, unchanged, poolCount = pool.Count, excelCount = excel.Count }
        });
    }

    public sealed class PoolImportApplyDto { public List<PoolImportChange> Changes { get; set; } = new(); }

    /// <summary>应用管理员勾选的导入变动到全局池：新增/移除成员、修改权重（只动权重，保留其余逐只参数）。
    /// 逐条幂等（新增已存在跳过、移除不存在跳过、改权重找不到跳过），并写入「入池/移除记录」审计。</summary>
    [HttpPost("pool/import/apply")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PoolImportApply([FromBody] PoolImportApplyDto dto)
    {
        var sel = dto.Changes ?? new();
        if (sel.Count == 0) return Ok(new { ok = false, msg = "未选择任何变动" });

        var json = await _config.GetGlobalPoolJsonAsync();
        JsonArray arr;
        try { arr = JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "[]" : json)!.AsArray(); } catch { arr = new(); }
        JsonObject? Find(string sym) => arr.OfType<JsonObject>()
            .FirstOrDefault(n => string.Equals(n["symbol"]?.GetValue<string>(), sym, StringComparison.OrdinalIgnoreCase));

        var logs = new List<PoolChangeLogRepository.Entry>();
        int added = 0, removed = 0, weighted = 0, skipped = 0;
        var today = DateTime.Now.ToString("yyyy-MM-dd");

        foreach (var ch in sel)
        {
            var sym = NormSym(ch.Symbol);
            if (sym == null) { skipped++; continue; }
            switch ((ch.Type ?? "").ToLowerInvariant())
            {
                case "add":
                    if (Find(sym) != null) { skipped++; break; }
                    var w = Math.Max(0, Math.Min(9, ch.NewWeight == 0 ? 5 : ch.NewWeight));
                    var obj = new JsonObject { ["symbol"] = sym, ["weight"] = w, ["keep"] = true, ["source"] = "manual", ["added_at"] = today };
                    if (!string.IsNullOrWhiteSpace(ch.Name)) obj["name"] = ch.Name;
                    arr.Add(obj);
                    logs.Add(new(sym, ch.Name, "manual_add", $"导入新增(权重{w})", "manual"));
                    added++; break;
                case "remove":
                    var rn = Find(sym);
                    if (rn == null) { skipped++; break; }
                    arr.Remove(rn);
                    logs.Add(new(sym, ch.Name, "manual_remove", "导入移除", "manual"));
                    removed++; break;
                case "weight":
                    var wn = Find(sym);
                    if (wn == null) { skipped++; break; }
                    var old = wn["weight"]?.GetValue<int>() ?? 5;
                    var nw = Math.Max(0, Math.Min(9, ch.NewWeight));
                    if (old == nw) { skipped++; break; }
                    wn["weight"] = nw;
                    logs.Add(new(sym, ch.Name, "weight_change", $"导入·权重 {old}→{nw}", "manual"));
                    weighted++; break;
                default: skipped++; break;
            }
        }

        var count = await _config.SetGlobalPoolAsync(arr.ToJsonString(), User.Identity?.Name ?? "admin", Uid, Ip);
        if (logs.Count > 0) { try { await _pcl.InsertManyAsync(today, logs); } catch { } }
        return Ok(new { ok = true, added, removed, weighted, skipped, count });
    }

    // ---------- 股票池：单客户覆盖（只改池内已有股票的逐只参数，不可增删成员） ----------

    /// <summary>读取某客户的池视图：全局成员 + 该客户的覆盖（被自定义的整只）。</summary>
    [HttpGet("clientpool")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetClientPool(string clientId)
    {
        var global = await _config.GetGlobalPoolAsync();
        var cfg = await _clients.GetConfigAsync(clientId);
        object overrides;
        try { overrides = JsonSerializer.Deserialize<object>(string.IsNullOrWhiteSpace(cfg?.StockPool) ? "[]" : cfg!.StockPool!)!; }
        catch { overrides = Array.Empty<object>(); }
        return Ok(new { ok = true, global, overrides });
    }

    public sealed class SaveClientPoolDto { public string ClientId { get; set; } = ""; public JsonElement Override { get; set; } }

    /// <summary>保存某客户的股票池覆盖（只含被自定义的整只）。"[]" = 一键还原全局。</summary>
    [HttpPost("clientpool")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SaveClientPool([FromBody] SaveClientPoolDto dto)
    {
        var json = dto.Override.ValueKind == JsonValueKind.Array ? dto.Override.GetRawText() : "[]";
        var ver = await _config.SaveClientPoolOverrideAsync(dto.ClientId, json, User.Identity?.Name ?? "admin", Uid, Ip);
        return Ok(new { ok = true, config_version = ver });
    }

    public sealed class AuthorizeDto { public string ClientId { get; set; } = ""; public bool Authorized { get; set; } }

    [HttpPost("authorize")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Authorize([FromBody] AuthorizeDto dto)
    {
        await _users.SetAuthorizedAsync(dto.ClientId, dto.Authorized, Uid, Ip);
        return Ok(new { ok = true });
    }

    public sealed class FreezeDto { public long UserId { get; set; } public bool Frozen { get; set; } }

    [HttpPost("freeze")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Freeze([FromBody] FreezeDto dto)
    {
        await _users.SetFrozenAsync(dto.UserId, dto.Frozen, Uid, Ip);
        return Ok(new { ok = true });
    }

    public sealed class CreateCustomerDto
    {
        public string Username { get; set; } = "";
        public string Account { get; set; } = "";
        public string TradingPassword { get; set; } = "";
        public string WebPassword { get; set; } = "";
        public string? Expire { get; set; }
        public string? RealName { get; set; }
        public string? DisplayName { get; set; }
        // 资金与风控（建号即设；空则用默认）
        public decimal? CapitalLimit { get; set; }
        public decimal? PerStockLimit { get; set; }
        public JsonElement StrategyParams { get; set; }
    }

    // ---------- 服务与接入（admin） ----------

    [HttpGet("settings")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetSettings()
    {
        var scan = await _settingsRepo.GetAsync(AutoScanKey);
        var maxc = await _settingsRepo.GetAsync(PoolMaxKey);
        return Ok(new
        {
            ok = true,
            access_key = _settings.AccessKey,
            port = _opt.ApiPort,
            bind = _opt.ApiBindAddress,
            auto_scan_enabled = string.Equals(scan, "true", StringComparison.OrdinalIgnoreCase),
            pool_max_count = int.TryParse(maxc, out var n) ? n : 0,
            pool_update_period = (await _settingsRepo.GetAsync("pool_update_period")) ?? "daily",
            pool_update_time = (await _settingsRepo.GetAsync("pool_update_time")) ?? "15:30",
            pool_last_update_date = await _settingsRepo.GetAsync("pool_last_update_date") ?? "",
            // 入池/出池规则（缺省=旧行为 入池1,3,4 / 出池1,2,4）
            pool_entry_ma = ((await _settingsRepo.GetAsync("pool_entry_ma")) ?? "true") == "true",
            pool_entry_dir_mode = (await _settingsRepo.GetAsync("pool_entry_dir_mode")) ?? "choch_pending",
            pool_entry_no_bear = ((await _settingsRepo.GetAsync("pool_entry_no_bear")) ?? "true") == "true",
            pool_exit_ma = ((await _settingsRepo.GetAsync("pool_exit_ma")) ?? "true") == "true",
            pool_exit_bear_mode = (await _settingsRepo.GetAsync("pool_exit_bear_mode")) ?? "bos"
        });
    }

    public sealed class PoolRulesDto
    {
        public bool EntryMa { get; set; } = true;
        public string? EntryDirMode { get; set; }   // off|choch_or_bos|choch_pending
        public bool EntryNoBear { get; set; } = true;
        public bool ExitMa { get; set; } = true;
        public string? ExitBearMode { get; set; }    // off|choch|bos
    }

    /// <summary>保存自动股票池的入池/出池技术规则（server_settings）。</summary>
    [HttpPost("settings/poolrules")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SavePoolRules([FromBody] PoolRulesDto dto)
    {
        static string Dir(string? v, params string[] ok) => (v != null && ok.Contains(v.Trim())) ? v.Trim() : ok[^1];
        await _settingsRepo.SetAsync("pool_entry_ma", dto.EntryMa ? "true" : "false");
        await _settingsRepo.SetAsync("pool_entry_dir_mode", Dir(dto.EntryDirMode, "off", "choch_or_bos", "choch_pending"));
        await _settingsRepo.SetAsync("pool_entry_no_bear", dto.EntryNoBear ? "true" : "false");
        await _settingsRepo.SetAsync("pool_exit_ma", dto.ExitMa ? "true" : "false");
        await _settingsRepo.SetAsync("pool_exit_bear_mode", Dir(dto.ExitBearMode, "off", "choch", "bos"));
        return Ok(new { ok = true });
    }

    public sealed class ScanSettingsDto
    {
        public bool AutoScanEnabled { get; set; }
        public int PoolMaxCount { get; set; }
        public string? PoolUpdatePeriod { get; set; }   // daily|weekly|monthly|off
        public string? PoolUpdateTime { get; set; }     // HH:mm
    }

    /// <summary>保存收盘后自动更新：总开关 + 池上限 + 周期 + 时间（server_settings）。</summary>
    [HttpPost("settings/scan")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SaveScanSettings([FromBody] ScanSettingsDto dto)
    {
        await _settingsRepo.SetAsync(AutoScanKey, dto.AutoScanEnabled ? "true" : "false");
        await _settingsRepo.SetAsync(PoolMaxKey, Math.Max(0, dto.PoolMaxCount).ToString());
        if (!string.IsNullOrWhiteSpace(dto.PoolUpdatePeriod)) await _settingsRepo.SetAsync("pool_update_period", dto.PoolUpdatePeriod!.Trim());
        if (!string.IsNullOrWhiteSpace(dto.PoolUpdateTime)) await _settingsRepo.SetAsync("pool_update_time", dto.PoolUpdateTime!.Trim());
        return Ok(new { ok = true });
    }

    /// <summary>手动触发整套股票池更新（后台运行，立即返回；用 pool/update/status 轮询）。</summary>
    [HttpPost("pool/update/run")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult RunPoolUpdate()
    {
        if (_poolUpdate.IsRunning) return Ok(new { ok = true, started = false, msg = "已在运行中" });
        _ = _poolUpdate.RunAsync("manual");
        return Ok(new { ok = true, started = true });
    }

    /// <summary>整套更新的状态/分步日志/本轮增删（内存）。</summary>
    [HttpGet("pool/update/status")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult PoolUpdateStatus() => Ok(_poolUpdate.StatusSnapshot());

    [HttpPost("settings/resetkey")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ResetKey()
    {
        var k = await _settings.ResetAsync();
        return Ok(new { ok = true, access_key = k });
    }

    /// <summary>新客户默认模板（资金与风控），存 server_settings。</summary>
    [HttpGet("defaultconfig")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetDefaultConfig()
    {
        var json = await _settingsRepo.GetAsync(DefaultConfigKey);
        if (string.IsNullOrWhiteSpace(json))
            json = $$"""{"capital_limit":{{DefaultClientConfig.CapitalLimit}},"per_stock_limit":{{DefaultClientConfig.PerStockLimit}},"strategy_params":{{DefaultClientConfig.StrategyParamsJson}}}""";
        return Content(json, "application/json");
    }

    public sealed class DefaultConfigDto
    {
        public decimal CapitalLimit { get; set; }
        public decimal PerStockLimit { get; set; }
        public JsonElement StrategyParams { get; set; }
    }

    [HttpPost("defaultconfig")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SaveDefaultConfig([FromBody] DefaultConfigDto dto)
    {
        var json = JsonSerializer.Serialize(new
        {
            capital_limit = dto.CapitalLimit,
            per_stock_limit = dto.PerStockLimit,
            strategy_params = dto.StrategyParams.ValueKind == JsonValueKind.Object
                ? JsonSerializer.Deserialize<JsonElement>(dto.StrategyParams.GetRawText())
                : JsonSerializer.Deserialize<JsonElement>("{}")
        });
        await _settingsRepo.SetAsync(DefaultConfigKey, json);
        return Ok(new { ok = true });
    }

    public sealed class DeleteCustomerDto { public string ClientId { get; set; } = ""; }

    [HttpPost("deletecustomer")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> DeleteCustomer([FromBody] DeleteCustomerDto dto)
    {
        await _users.DeleteCustomerAsync(dto.ClientId, Uid, Ip);
        return Ok(new { ok = true });
    }

    [HttpPost("createcustomer")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> CreateCustomer([FromBody] CreateCustomerDto dto)
    {
        DateTime? exp = DateTime.TryParse(dto.Expire, out var d) ? d : null;
        ClientConfigUpdate? init = null;
        if (dto.CapitalLimit is not null || dto.PerStockLimit is not null
            || dto.StrategyParams.ValueKind == JsonValueKind.Object)
        {
            init = new ClientConfigUpdate
            {
                CapitalLimit = dto.CapitalLimit,
                PerStockLimit = dto.PerStockLimit,
                StrategyParamsJson = dto.StrategyParams.ValueKind == JsonValueKind.Object ? dto.StrategyParams.GetRawText() : null
            };
        }
        // 不设单独交易账号：账号 = 登录用户名（客户端用 用户名+交易密码 连接）
        var account = string.IsNullOrWhiteSpace(dto.Account) ? dto.Username : dto.Account;
        await _users.CreateCustomerAsync(dto.Username, account, dto.TradingPassword, dto.WebPassword,
            exp, dto.DisplayName, dto.RealName, Uid, Ip, init);
        return Ok(new { ok = true });
    }

    // ---------- 客户管理（admin） ----------
    [HttpGet("customers")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> Customers() => Ok(await _userRepo.ListCustomersAsync());

    public sealed class UpdateCustomerDto { public long UserId { get; set; } public string? RealName { get; set; } public string? DisplayName { get; set; } public string? Expire { get; set; } public bool? MaskHoldings { get; set; } }

    [HttpPost("customers/update")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> UpdateCustomer([FromBody] UpdateCustomerDto dto)
    {
        if (dto.DisplayName is not null) await _userRepo.SetDisplayNameAsync(dto.UserId, dto.DisplayName);
        if (dto.RealName is not null) await _userRepo.SetRealNameAsync(dto.UserId, dto.RealName);
        if (dto.MaskHoldings is not null) await _userRepo.SetMaskHoldingsAsync(dto.UserId, dto.MaskHoldings.Value);
        await _userRepo.SetExpireAsync(dto.UserId, DateTime.TryParse(dto.Expire, out var d) ? d : null);
        await _audit().LogAsync(Uid, null, "update_customer", JsonSerializer.Serialize(new { dto.UserId, dto.DisplayName, dto.Expire, dto.MaskHoldings }), Ip);
        return Ok(new { ok = true });
    }

    public sealed class ResetPwDto { public long UserId { get; set; } public string? WebPassword { get; set; } public string? TradingPassword { get; set; } }

    [HttpPost("customers/resetpw")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ResetPw([FromBody] ResetPwDto dto)
    {
        if (!string.IsNullOrEmpty(dto.WebPassword)) await _userRepo.SetWebPasswordAsync(dto.UserId, Core.Security.PasswordHasher.Hash(dto.WebPassword));
        if (!string.IsNullOrEmpty(dto.TradingPassword)) await _userRepo.SetTradingPasswordAsync(dto.UserId, Core.Security.PasswordHasher.Hash(dto.TradingPassword));
        await _audit().LogAsync(Uid, null, "reset_password", JsonSerializer.Serialize(new { dto.UserId, web = !string.IsNullOrEmpty(dto.WebPassword), trading = !string.IsNullOrEmpty(dto.TradingPassword) }), Ip);
        return Ok(new { ok = true });
    }

    // ---------- 选股历史（DeepSeek 每日选股记录）----------
    [HttpGet("stockpicks")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> StockPicks(string? date = null, string? q = null, int limit = 1000)
    {
        date = string.IsNullOrWhiteSpace(date) ? null : date.Trim();
        q = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        return Ok(await _picks.ListAsync(date, q, limit));
    }

    [HttpGet("stockpicks/dates")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> StockPickDates() => Ok(await _picks.DatesAsync());

    /// <summary>入池/移除记录：股票池成员增删（自动 add/remove/cull + 人工 manual_*）+ 原因。</summary>
    [HttpGet("poolevents")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PoolEvents(string? date = null, string? action = null, string? q = null, int limit = 1000)
    {
        date = string.IsNullOrWhiteSpace(date) ? null : date.Trim();
        action = string.IsNullOrWhiteSpace(action) ? null : action.Trim();
        q = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        return Ok(await _pcl.ListAsync(date, action, q, limit));
    }

    // ---------- 公告 ----------
    [HttpGet("announcements")]
    [Authorize(Policy = "AnyUser")]
    public async Task<IActionResult> Announcements() => Ok(await _ann.ListAsync(enabledOnly: !IsAdmin));

    public sealed class AnnDto { public long? Id { get; set; } public string Title { get; set; } = ""; public string? Content { get; set; } public bool Popup { get; set; } public bool Enabled { get; set; } = true; }

    [HttpPost("announcements")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> SaveAnnouncement([FromBody] AnnDto dto)
    {
        var id = await _ann.UpsertAsync(dto.Id, dto.Title, dto.Content, dto.Popup, dto.Enabled, User.Identity?.Name);
        return Ok(new { ok = true, id });
    }

    public sealed class IdDto { public long Id { get; set; } }

    [HttpPost("announcements/delete")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> DeleteAnnouncement([FromBody] IdDto dto)
    { await _ann.DeleteAsync(dto.Id); return Ok(new { ok = true }); }

    // ---------- 报表 ----------
    [HttpGet("report/global")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ReportGlobal() => Ok(await _read.GlobalEquitySeriesAsync());

    [HttpGet("report/stats")]
    public async Task<IActionResult> ReportStats(string clientId)
    {
        if (!await CanAccessAsync(clientId)) return Forbid();
        return Ok(await _read.StatsAsync(clientId));
    }

    /// <summary>报表汇总指标（clientId 空=全局，仅 admin）。胜率/夏普/连盈连亏/最大收益亏损/回撤/总收益。</summary>
    [HttpGet("report/summary")]
    public async Task<IActionResult> ReportSummary(string? clientId)
    {
        if (string.IsNullOrEmpty(clientId)) { if (!IsAdmin) return Forbid(); clientId = null; }
        else if (!await CanAccessAsync(clientId)) return Forbid();
        var res = await _reportCache.GetOrComputeAsync("sum:" + (clientId ?? "__all__"), async () =>
        {
            var orders = await _read.OrdersForReportAsync(clientId);
            var nav = await _read.DailyNavAsync(clientId);
            var pos = await _read.ReportPositionsAsync(clientId);
            return (object)ReportService.Summary(orders, nav, pos);
        });
        return Ok(res);
    }

    /// <summary>收益日历（scope=year|month|day；day 需 year+month，month 需 year）。clientId 空=全局。</summary>
    [HttpGet("report/calendar")]
    public async Task<IActionResult> ReportCalendar(string? clientId, string scope = "month", int? year = null, int? month = null)
    {
        if (string.IsNullOrEmpty(clientId)) { if (!IsAdmin) return Forbid(); clientId = null; }
        else if (!await CanAccessAsync(clientId)) return Forbid();
        var nav = await _read.DailyNavAsync(clientId);
        return Ok(ReportService.Calendar(nav, scope, year, month));
    }

    /// <summary>个股历史盈亏（已实现 FIFO + 当前持仓浮盈 + 名称）。clientId 空=全局。</summary>
    [HttpGet("report/symbols")]
    public async Task<IActionResult> ReportSymbols(string? clientId)
    {
        if (string.IsNullOrEmpty(clientId)) { if (!IsAdmin) return Forbid(); clientId = null; }
        else if (!await CanAccessAsync(clientId)) return Forbid();
        var res = await _reportCache.GetOrComputeAsync("sym:" + (clientId ?? "__all__"), async () =>
        {
            var orders = await _read.OrdersForReportAsync(clientId);
            var pos = await _read.ReportPositionsAsync(clientId);
            var names = await _read.SymbolNamesAsync(clientId);
            return (object)ReportService.PerSymbol(orders, pos, names);
        });
        return Ok(await ViewerMaskAsync() ? DataMasker.MaskObject(res) : res);
    }

    /// <summary>持仓明细 + 按账户汇总 + 总汇总。clientId 空=全局（仅 admin），供首页/报表持仓明细用。</summary>
    [HttpGet("report/positions")]
    public async Task<IActionResult> ReportPositionsDetail(string? clientId)
    {
        if (string.IsNullOrEmpty(clientId)) { if (!IsAdmin) return Forbid(); clientId = null; }
        else if (!await CanAccessAsync(clientId)) return Forbid();
        var positions = await _read.PositionsDetailAsync(clientId);
        var accounts = await _read.AccountSummaryAsync(clientId);
        var total = new
        {
            market_value = accounts.Sum(a => a.MarketValue),
            net_value = accounts.Sum(a => a.NetValue),
            pnl_total = accounts.Sum(a => a.PnlTotal),
            pnl_day = accounts.Sum(a => a.PnlDay),
            pos_pnl = accounts.Sum(a => a.PosPnl),
        };
        var mask = await ViewerMaskAsync();
        return Ok(new { positions = mask ? DataMasker.MaskObject(positions) : (object)positions, accounts, total });
    }

    // ---------- 买卖记录 ----------
    [HttpGet("orders/today")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> OrdersToday(string? clientId = null)
    {
        var todayStart = new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds();
        return Ok(await _read.OrdersTodayAsync(todayStart, string.IsNullOrEmpty(clientId) ? null : clientId));
    }

    [HttpGet("orders/search")]
    public async Task<IActionResult> OrdersSearch(string? clientId, long? from, long? to, string? symbol, string? source = null)
    {
        if (!IsAdmin)
        {
            if (string.IsNullOrEmpty(clientId) || !await CanAccessAsync(clientId)) return Forbid();
        }
        var rows = await _read.OrdersSearchAsync(clientId, from, to, symbol, source);
        return Ok(await ViewerMaskAsync() ? DataMasker.MaskDynamicRows(rows) : (object)rows);
    }

    // ---------- P1 合规监控 & 紧急 Kill-Switch（2025-07-07 细则）----------
    public sealed class RiskActionDto
    {
        public string? ClientId { get; set; }
        public string Password { get; set; } = "";
        public string? Reason { get; set; }
        public bool CancelAll { get; set; } = true;
        public bool StartRunning { get; set; } = false;
    }

    [HttpGet("risk/compliance")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult RiskCompliance()
        => Ok(new { ok = true, data = _compliance.GetFleetSummary(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) });

    /// <summary>紧急急停（Kill-Switch）：需二次校验当前管理员密码；停单并向目标/全部客户端下发全撤指令。</summary>
    [HttpPost("risk/kill-switch")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> RiskKillSwitch([FromBody] RiskActionDto dto)
    {
        var me = User.Identity?.Name ?? "";
        if (await _users.ValidateWebLoginAsync(me, dto?.Password ?? "") is null)
            return StatusCode(403, new { ok = false, msg = "管理员二次密码校验失败" });

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var targetId = string.IsNullOrWhiteSpace(dto?.ClientId) ? null : dto!.ClientId!.Trim();
        var targets = new List<string>();
        if (targetId is not null)
        {
            targets.Add(targetId);
        }
        else
        {
            var rows = await _read.ClientRowsAsync();
            foreach (var r in rows)
            {
                string? cid = (string?)r.client_id;
                if (!string.IsNullOrEmpty(cid)) targets.Add(cid);
            }
        }

        var reason = string.IsNullOrWhiteSpace(dto?.Reason) ? "manual_kill_switch" : dto!.Reason!.Trim();
        var payload = JsonSerializer.Serialize(new { cancel_all = dto?.CancelAll ?? true, reason });
        var cmdIds = new List<string>();
        foreach (var cid in targets)
        {
            await _clients.UpdateConfigAsync(cid, new ClientConfigUpdate { Running = false }, me, now);
            cmdIds.Add(await _commands.EnqueueAsync(cid, "kill_switch", payload, me, now));
        }
        _compliance.SetKillSwitch(targetId, active: true, now);
        HttpContext.RequestServices.GetService<XbyFund.Web.Hubs.TerminalBroadcaster>()
            ?.PublishAdmin("compliance", targetId, $"已触发紧急急停（范围：{targetId ?? "ALL"}，{targets.Count} 端）", new { action = "kill_switch", scope = targetId ?? "ALL" });
        HttpContext.RequestServices.GetService<AlertWebhookService>()
            ?.FireAndForget("P0", "紧急急停 Kill-Switch 已触发",
                $"操作人：`{me}` | 范围：`{targetId ?? "ALL"}`（影响 {targets.Count} 端）| 全撤：{(dto?.CancelAll ?? true ? "是" : "否")}\n原因：{reason}",
                dedupKey: $"ks:{targetId ?? "ALL"}");
        await _audit().LogAsync(Uid, targetId, "kill_switch",
            JsonSerializer.Serialize(new { scope = targetId ?? "ALL", count = targets.Count, cancel_all = dto?.CancelAll ?? true, reason }), Ip);
        return Ok(new { ok = true, scope = targetId ?? "ALL", affected = targets.Count, cmd_ids = cmdIds });
    }

    /// <summary>解除急停标记（默认不自动恢复下单，除非显式传 startRunning=true）。</summary>
    [HttpPost("risk/resume")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> RiskResume([FromBody] RiskActionDto dto)
    {
        var me = User.Identity?.Name ?? "";
        if (await _users.ValidateWebLoginAsync(me, dto?.Password ?? "") is null)
            return StatusCode(403, new { ok = false, msg = "管理员二次密码校验失败" });

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var targetId = string.IsNullOrWhiteSpace(dto?.ClientId) ? null : dto!.ClientId!.Trim();
        _compliance.SetKillSwitch(targetId, active: false, now);
        if (targetId is not null)
        {
            await _commands.EnqueueAsync(targetId, "risk_resume",
                JsonSerializer.Serialize(new { start_running = dto?.StartRunning ?? false }), me, now);
            if (dto?.StartRunning == true)
                await _clients.UpdateConfigAsync(targetId, new ClientConfigUpdate { Running = true }, me, now);
        }
        await _audit().LogAsync(Uid, targetId, "risk_resume",
            JsonSerializer.Serialize(new { scope = targetId ?? "ALL", start_running = dto?.StartRunning ?? false }), Ip);
        HttpContext.RequestServices.GetService<XbyFund.Web.Hubs.TerminalBroadcaster>()
            ?.PublishAdmin("compliance", targetId, $"已解除急停标记（范围：{targetId ?? "ALL"}）", new { action = "risk_resume", scope = targetId ?? "ALL" });
        HttpContext.RequestServices.GetService<AlertWebhookService>()
            ?.FireAndForget("P1", "急停标记已解除",
                $"操作人：`{me}` | 范围：`{targetId ?? "ALL"}` | 自动恢复运行：{(dto?.StartRunning == true ? "是" : "否")}",
                dedupKey: $"resume:{targetId ?? "ALL"}");
        return Ok(new { ok = true, scope = targetId ?? "ALL", start_running = dto?.StartRunning ?? false });
    }

    /// <summary>单独下发全撤指令（需管理员密码二次确认）。</summary>
    [HttpPost("risk/cancel-all")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> RiskCancelAll([FromBody] RiskActionDto dto)
    {
        var me = User.Identity?.Name ?? "";
        if (await _users.ValidateWebLoginAsync(me, dto?.Password ?? "") is null)
            return StatusCode(403, new { ok = false, msg = "管理员二次密码校验失败" });

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var targetId = string.IsNullOrWhiteSpace(dto?.ClientId) ? null : dto!.ClientId!.Trim();
        var targets = new List<string>();
        if (targetId is not null) targets.Add(targetId);
        else
        {
            foreach (var r in await _read.ClientRowsAsync())
                if (!string.IsNullOrEmpty((string?)r.client_id)) targets.Add((string)r.client_id);
        }
        foreach (var cid in targets)
            await _commands.EnqueueAsync(cid, "cancel_all", JsonSerializer.Serialize(new { reason = dto?.Reason ?? "manual_cancel_all" }), me, now);
        await _audit().LogAsync(Uid, targetId, "cancel_all", JsonSerializer.Serialize(new { scope = targetId ?? "ALL", count = targets.Count }), Ip);
        HttpContext.RequestServices.GetService<XbyFund.Web.Hubs.TerminalBroadcaster>()
            ?.PublishAdmin("compliance", targetId, $"已下发全撤指令（范围：{targetId ?? "ALL"}，{targets.Count} 端）", new { action = "cancel_all", scope = targetId ?? "ALL" });
        HttpContext.RequestServices.GetService<AlertWebhookService>()
            ?.FireAndForget("P0", "全撤指令已下发",
                $"操作人：`{me}` | 范围：`{targetId ?? "ALL"}`（影响 {targets.Count} 端）\n原因：{dto?.Reason ?? "manual_cancel_all"}",
                dedupKey: $"cancelall:{targetId ?? "ALL"}");
        return Ok(new { ok = true, scope = targetId ?? "ALL", affected = targets.Count });
    }

    /// <summary>清空买卖记录（admin）。source=strategy/broker/all；clientId 限定账户。</summary>
    [HttpPost("orders/clear")]
    public async Task<IActionResult> OrdersClear(string? clientId, string? source = null)
    {
        if (!IsAdmin) return Forbid();
        var n = await _read.ClearOrdersAsync(clientId, source);
        return Ok(new { ok = true, deleted = n });
    }

    // ---------- 运行日志（连接/断开/注册）----------
    [HttpGet("connlogs")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ConnLogs(long? from, long? to, string? clientId, int limit = 500)
        => Ok(await _conn.ListAsync(from, to, string.IsNullOrEmpty(clientId) ? null : clientId, limit));

    // ---------- 策略日志（客户端 Python _log 转发，client_logs）----------
    [HttpGet("clientlogs")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ClientLogs(long? from, long? to, string? clientId, string? level, int limit = 500)
        => Ok(await _read.ClientLogsAsync(string.IsNullOrEmpty(clientId) ? null : clientId, from, to,
                                          string.IsNullOrEmpty(level) ? null : level, limit));

    // WebDataController 无 AuditRepository 注入，这里用 UserService 间接审计（已有审计在各 service）；提供本地存根。
    private AuditRepository _audit() => HttpContext.RequestServices.GetRequiredService<AuditRepository>();
}
