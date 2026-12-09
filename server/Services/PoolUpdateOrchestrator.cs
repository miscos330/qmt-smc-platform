using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using XbyFund.Core.Contracts;
using XbyFund.Core.Options;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

/// <summary>
/// 收盘后自动更新股票池的整套编排（被调度器 PoolUpdateService 与 WEB/WPF 手动触发共用）：
///  1) 取在线客户端（无则跳过、不动池）
///  2) deepcode「每日选股」发现候选
///  3) 一次客户端验证回合（日图风控+MA5≥MA200）—— 兼顾现有非固定股的 MA 移除、新候选入池、持仓纳入
///  4) 按 股票池自动更新逻辑.md 合并：keep 恒留 / 非固定 MA5&lt;MA200 移除 / 新候选 pass 才入 / 持仓 MA5≥MA200 纳入
///  5) 池满 → deepcode「筛选股票池」技能淘汰（读 股票池.txt+最大数量.txt，写 {date}筛选股票池.txt）保留 上限−固定数 只
///  6) 落库 + 同步 <cli_work_dir>\股票池.txt(当前非固定股)；内存保留分步日志与本轮增删供 WEB/WPF 展示。
/// 任一步异常都安全中止、绝不写坏池。进程重启清空内存状态。
/// </summary>
public sealed class PoolUpdateOrchestrator
{
    private readonly DeepSeekService _ds;
    private readonly PoolValidationService _val;
    private readonly ConfigService _config;
    private readonly ReadRepository _read;
    private readonly SettingsRepository _settings;
    private readonly CommandRepository _commands;
    private readonly SymbolResolver _resolver;
    private readonly StockPickRepository _picks;
    private readonly PoolChangeLogRepository _pcl;
    private readonly SectorRepository _sectors;
    private readonly AnnouncementRiskService _annRisk;
    private readonly ILogger<PoolUpdateOrchestrator> _log;

    public PoolUpdateOrchestrator(DeepSeekService ds, PoolValidationService val, ConfigService config,
        ReadRepository read, SettingsRepository settings, CommandRepository commands,
        SymbolResolver resolver, StockPickRepository picks, PoolChangeLogRepository pcl,
        SectorRepository sectors, ILogger<PoolUpdateOrchestrator> log, AnnouncementRiskService? annRisk = null)
    {
        _ds = ds; _val = val; _config = config; _read = read;
        _settings = settings; _commands = commands; _resolver = resolver; _picks = picks;
        _pcl = pcl; _sectors = sectors; _log = log; _annRisk = annRisk ?? new AnnouncementRiskService();
    }

    /// <summary>新入池条目：从全局默认 strategy_params 继承风控参数 + 解析中文名。
    /// max_capital_ratio←per_stock_capital_ratio；max_risk_ratio←per_stock_risk_ratio（并行）；
    /// auto_tp←enable_tp；auto_sl←enable_sl；auto_trail←enable_atr_stop；trail_ratio←trail_ratio。</summary>
    private async Task<PoolEntry> NewEntryAsync(string symbol, string source, string today)
    {
        var e = new PoolEntry { Symbol = symbol, Keep = false, Source = source, AddedAt = today };
        try
        {
            var sp = await LoadDefaultParamsAsync();
            decimal D(string k, decimal dv) => sp.TryGetValue(k, out var v) ? v : dv;
            bool B(string k, bool dv) => sp.TryGetValue(k, out var v) ? v != 0m : dv;
            e.MaxCapitalRatio = D("per_stock_capital_ratio", 0m);
            e.MaxRiskRatio = D("per_stock_risk_ratio", 0m);
            e.AutoTp = B("enable_tp", false);
            e.AutoSl = B("enable_sl", true);
            e.AutoTrail = B("enable_atr_stop", false);
            e.TrailRatio = D("trail_ratio", 50m);
        }
        catch (Exception ex) { _log.LogWarning(ex, "NewEntry inherit params failed {sym}", symbol); }
        // 名称：优先用强客户端回报的名称（权威，覆盖科创板等）；缺失才回退服务端东财解析。
        if (_entryNames.TryGetValue(Norm(symbol), out var cn) && !string.IsNullOrWhiteSpace(cn))
            e.Name = cn;
        else
        {
            try
            {
                var r = await _resolver.ResolveAsync(symbol);
                if (r.Ok && !string.IsNullOrWhiteSpace(r.Name)) e.Name = r.Name;
            }
            catch (Exception ex) { _log.LogWarning(ex, "NewEntry resolve name failed {sym}", symbol); }
        }
        return e;
    }

    /// <summary>读全局「默认设置(新客户模板)」的 strategy_params 为数值字典（缺则用 DefaultClientConfig 默认）。</summary>
    private async Task<Dictionary<string, decimal>> LoadDefaultParamsAsync()
    {
        var outp = new Dictionary<string, decimal>(OIC);
        string? json = null;
        try { json = await _settings.GetAsync("default_config"); } catch { }
        try
        {
            JsonElement sp;
            if (!string.IsNullOrWhiteSpace(json))
            {
                using var doc = JsonDocument.Parse(json);
                sp = doc.RootElement.TryGetProperty("strategy_params", out var s) ? s.Clone() : default;
            }
            else
            {
                using var doc = JsonDocument.Parse(DefaultClientConfig.StrategyParamsJson);
                sp = doc.RootElement.Clone();
            }
            if (sp.ValueKind == JsonValueKind.Object)
                foreach (var p in sp.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDecimal(out var d)) outp[p.Name] = d;
                    else if (p.Value.ValueKind == JsonValueKind.True) outp[p.Name] = 1m;
                    else if (p.Value.ValueKind == JsonValueKind.False) outp[p.Name] = 0m;
                }
        }
        catch (Exception ex) { _log.LogWarning(ex, "LoadDefaultParams failed"); }
        return outp;
    }

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    private static readonly StringComparer OIC = StringComparer.OrdinalIgnoreCase;

    private readonly object _gate = new();
    private bool _running;
    private string _trigger = "";
    private long _startedTs, _finishedTs;
    private string _summary = "(尚未运行)";
    private readonly List<string> _steps = new();
    public sealed record ChangeRec(string Time, string Code, string Action, string Reason, string Name = "");
    private readonly List<ChangeRec> _changes = new();

    /// <summary>可配置的入池/出池规则（存 server_settings，WEB 后台设置）。规则评估在服务端，
    /// 客户端只回报原始 D1 事实标志（见 Flags）。缺省=旧行为 入池1,3,4 / 出池1,2,4。</summary>
    private sealed record PoolRules(bool EntryMa, string EntryDir, bool EntryNoBear,
                                    bool ExitMa, string ExitBear);
    /// <summary>客户端回报的单只 D1 原始事实标志（bool? 容错未知）。</summary>
    private sealed record Flags(bool? Ma, bool? ChochPending, bool? BullChoch, bool? BullBos,
                                bool? BearChoch, bool? BearBos);
    private Dictionary<string, string> _entryNames = new(StringComparer.OrdinalIgnoreCase);  // 客户端回报名称(symbol->name)

    public bool IsRunning { get { lock (_gate) return _running; } }
    // WPF 直读用（内存）
    public string CurrentSummary { get { lock (_gate) return _summary; } }
    public List<string> CurrentSteps { get { lock (_gate) return _steps.ToList(); } }
    public List<string> CurrentChangeLines
    {
        get { lock (_gate) return _changes.Select(c => $"{c.Time} {(c.Action == "add" ? "＋" : "－")}{(string.IsNullOrWhiteSpace(c.Name) ? c.Code : c.Name + "(" + c.Code + ")")} ({c.Reason})").ToList(); }
    }

    public object StatusSnapshot()
    {
        lock (_gate)
            return new
            {
                running = _running, trigger = _trigger,
                started_ts = _startedTs, finished_ts = _finishedTs,
                summary = _summary, steps = _steps.ToList(), changes = _changes.ToList()
            };
    }

    private void Step(string s)
    {
        lock (_gate) { _steps.Add($"{DateTime.Now:HH:mm:ss} {s}"); if (_steps.Count > 200) _steps.RemoveAt(0); }
        _log.LogInformation("[pool-update] {Step}", s);
    }
    private void Change(string code, string action, string reason, string name = "")
    {
        lock (_gate) _changes.Add(new ChangeRec(DateTime.Now.ToString("HH:mm:ss"), code, action, reason, name ?? ""));
    }

    /// <summary>执行整套更新。trigger=schedule|manual。并发保护：已在运行则直接返回。</summary>
    public async Task RunAsync(string trigger, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_running) { _log.LogInformation("[pool-update] already running, skip ({T})", trigger); return; }
            _running = true; _trigger = trigger; _startedTs = Now(); _finishedTs = 0;
            _steps.Clear(); _changes.Clear(); _summary = "运行中";
        }
        try { await RunInnerAsync(trigger, ct); }
        catch (Exception ex) { Step("异常中止：" + ex.Message); lock (_gate) _summary = "异常：" + ex.Message; }
        finally { lock (_gate) { _running = false; _finishedTs = Now(); } }
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private async Task RunInnerAsync(string trigger, CancellationToken ct)
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        Step($"开始（{trigger}），日期 {today}");

        // 1) 在线客户端（优先 authorized）
        string? clientId = null; bool clientAuth = false;
        foreach (var r in await _read.ClientRowsAsync())
        {
            var d = (IDictionary<string, object>)r;
            if (Str(d, "status") != "online") continue;
            var id = Str(d, "client_id");
            var auth = d.TryGetValue("authorized", out var a) && a != null && ToInt(a) != 0;
            if (clientId == null || (auth && !clientAuth)) { clientId = id; clientAuth = auth; }
            if (auth) break;
        }
        if (string.IsNullOrWhiteSpace(clientId)) { Step("跳过：无在线客户端，不动池"); lock (_gate) _summary = "跳过：无在线客户端"; return; }
        Step($"在线客户端 {clientId}（authorized={clientAuth}）");

        // 2) 发现候选
        var candidates = new List<string>();
        var picks = new List<DeepSeekService.StockPick>();
        var pickModel = "cli";
        try
        {
            if (await _ds.IsCliModeAsync())
            {
                var prompt = await _ds.BuildCliDiscoverPromptAsync(today);
                var jobId = await _ds.StartCliJobAsync("更新股票池", today, prompt, DeepSeekService.JobParse.Codes,
                    DeepSeekService.SkillResultFileName(today));
                Step("已触发 deepcode「每日选股」，等待结果（可较久）…");
                var job = await WaitJobAsync(jobId, ct);
                if (job != null && job.Ok) { candidates = job.Codes.ToList(); picks = job.Picks; pickModel = job.Model; }
                Step($"发现候选 {candidates.Count} 只" + (job is { Ok: true } ? "" : $"（失败：{job?.Msg ?? "超时"}）"));
            }
            else
            {
                var r = await _ds.DiscoverAsync(today);
                if (r.Ok) { candidates = r.Codes; picks = DeepSeekService.ExtractPicks(r.Raw); pickModel = r.Model; }
                Step($"发现候选 {candidates.Count} 只" + (r.Ok ? "" : $"（失败：{r.Msg}）"));
            }
        }
        catch (Exception ex) { Step("发现异常：" + ex.Message); }

        // 2b) 选股记录入库（代码/名称/板块/概念/理由）-> 「选股历史」页。
        // 新格式 deepcode 输出自带名称；旧/API 格式名称可能为空(前端回退显示代码)。
        try
        {
            if (picks.Count > 0)
            {
                var rows = picks.Select(p => (p.Code, p.Name, p.Board, p.Concept, p.Reason)).ToList();
                var n = await _picks.InsertManyAsync(today, rows, pickModel);
                Step($"选股记录入库 {n} 条");
            }
        }
        catch (Exception ex) { Step("选股入库异常：" + ex.Message); }

        // 2c) 板块本地库 + 板块热度 + 潜在板块扫描（板块定义以 DeepSeek 为准，非 QMT）。
        var codeSector = new Dictionary<string, string>(OIC);      // 规范代码 -> 板块（daily board / 潜在扫描 sector）
        var sectorHeat = new Dictionary<string, int>(StringComparer.Ordinal);
        var potentialCodes = new HashSet<string>(OIC);             // 来自潜在板块扫描的代表股（入池时 source=potential）
        try
        {
            // 每日选股 board -> sector_stocks(daily) + 建 code->sector
            foreach (var p in picks)
            {
                if (string.IsNullOrWhiteSpace(p.Board)) continue;
                var nc = DeepSeekService.NormalizeCode(p.Code); if (nc == null) continue;
                codeSector[nc] = p.Board.Trim();
            }
            var dailyRows = picks.Where(p => !string.IsNullOrWhiteSpace(p.Board) && DeepSeekService.NormalizeCode(p.Code) != null)
                .Select(p => (p.Board.Trim(), DeepSeekService.NormalizeCode(p.Code)!, (string?)p.Name, "daily", false));
            await _sectors.UpsertStocksAsync(dailyRows, today, Now());
            // 板块热度：每日选股板块重叠度（决策①：仅每日选股）
            int lookback = int.TryParse(await _settings.GetAsync("sector_heat_lookback_days"), out var lb) && lb > 0 ? lb : 1;
            foreach (var kv in await _sectors.HeatMapAsync(today, lookback)) sectorHeat[kv.Key] = kv.Value;
        }
        catch (Exception ex) { Step("板块入库/热度异常：" + ex.Message); }

        var scanEnabled = !string.Equals((await _settings.GetAsync("potential_sector_scan_enabled") ?? "true").Trim(), "false", StringComparison.OrdinalIgnoreCase);
        if (scanEnabled)
        {
            try
            {
                if (await _ds.IsCliModeAsync())
                {
                    var ymd = DateTime.Now.ToString("yyyyMMdd");
                    var sp = await _settings.GetAsync("deepseek_cli_sector_scan_prompt");
                    var prompt = string.IsNullOrWhiteSpace(sp) ? DeepSeekService.DefaultCliSectorScanPrompt : sp.Trim();
                    var jobId = await _ds.StartCliJobAsync("潜在板块扫描", today, prompt, DeepSeekService.JobParse.Codes,
                        DeepSeekService.SectorScanResultFileName(ymd));
                    Step("已触发 deepcode「潜在板块扫描」，等待结果…");
                    var job = await WaitJobAsync(jobId, ct);
                    if (job is { Ok: true })
                    {
                        var secRows = DeepSeekService.ExtractSectors(job.Raw);
                        if (secRows.Count > 0)
                        {
                            await _sectors.InsertScansAsync(secRows.Select(r => (r.Sector, r.Code, (string?)r.Name, r.Rank)), today, job.Model, Now());
                            await _sectors.UpsertStocksAsync(secRows.Select(r => (r.Sector, r.Code, (string?)r.Name, "potential", true)), today, Now());
                            int added = 0;
                            foreach (var r in secRows)
                            {
                                if (!codeSector.ContainsKey(r.Code)) codeSector[r.Code] = r.Sector;
                                potentialCodes.Add(r.Code);
                                if (!candidates.Contains(r.Code)) { candidates.Add(r.Code); added++; }
                            }
                            Step($"潜在板块扫描：{secRows.Select(r => r.Sector).Distinct().Count()} 板块 / 代表股 {secRows.Count} 只（并入候选 {added} 只）");
                        }
                        else Step("潜在板块扫描：未解析到板块行");
                    }
                    else Step($"潜在板块扫描失败：{job?.Msg ?? "超时"}");
                }
                else Step("潜在板块扫描：仅 CLI 模式支持，跳过");
            }
            catch (Exception ex) { Step("潜在板块扫描异常：" + ex.Message); }
        }

        // 3) 客户端验证回合（现有非固定 ∪ 候选 ∪ 持仓）
        var pool = await _config.GetGlobalPoolAsync();
        var keepEntries = pool.Where(p => p.Keep).ToList();
        var nonKeep = pool.Where(p => !p.Keep).ToList();
        var holdings = (await _read.PositionsAsync(clientId!))
            .Select(p => Str((IDictionary<string, object>)p, "symbol")).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();

        var combined = new List<string>();
        void Addc(string? s) { var n = DeepSeekService.NormalizeCode(s ?? ""); if (n != null && !combined.Contains(n)) combined.Add(n); }
        foreach (var e in nonKeep) Addc(e.Symbol);
        foreach (var c in candidates) Addc(c);
        foreach (var h in holdings) Addc(h);

        var results = new Dictionary<string, Flags>(OIC);
        if (combined.Count > 0)
        {
            var batch = _val.SetPending(clientId!, combined);
            var payload = JsonSerializer.Serialize(new { batch_id = batch, codes = combined });
            await _commands.EnqueueAsync(clientId!, "validate_pool_candidates", payload, "auto-pool", Now());
            Step($"下发客户端验证 {combined.Count} 只，等待回报…");
            var got = await WaitValidationAsync(ct);
            results = ParseResults(_val.Get().ResultsJson);
            _entryNames = ParseNames(_val.Get().ResultsJson);   // 客户端回报的股票名称（权威）
            Step(got ? $"收到验证结果 {results.Count} 只" : "验证超时：未收到客户端回报（本轮按现状保守处理）");
        }

        // 4) 重构池（按可配置入池/出池规则合并；规则评估在服务端）
        var rules = await LoadPoolRulesAsync();
        Step("入池/出池规则：" + DescribeRules(rules));
        var final = new List<PoolEntry>();                            // keep=true 恒留（出池规则1）
        var have = new HashSet<string>(OIC);
        foreach (var e in keepEntries)                                // 固定项也去重：同代码只留首次（防存量重复带入）
            if (have.Add(Norm(e.Symbol))) final.Add(e);

        foreach (var e in nonKeep)                                    // 非固定：命中任一启用的出池触发器即移除
        {
            var n = Norm(e.Symbol);
            if (results.TryGetValue(n, out var f))
            {
                var rr = RemoveReason(f, rules);
                if (rr != null) { Change(n, "remove", rr, e.Name ?? ""); continue; }
            }
            // 回填：保留的旧条目若缺中文名，用强客户端回报名补上
            if (string.IsNullOrWhiteSpace(e.Name) && _entryNames.TryGetValue(n, out var cn) && !string.IsNullOrWhiteSpace(cn)) e.Name = cn;
            if (have.Add(n)) final.Add(e);
        }
        foreach (var h in holdings)                                   // 持仓纳入：未触发任何出池规则才纳入
        {
            var n = Norm(h);
            if (have.Contains(n)) continue;
            if (results.TryGetValue(n, out var f) && RemoveReason(f, rules) == null)
            { var ne = await NewEntryAsync(n, "holding", today); final.Add(ne); have.Add(n); Change(n, "add", "持仓纳入（未触发出池规则）", ne.Name ?? ""); }
        }
        bool annVetoEnabled = !string.Equals((await _settings.GetAsync("pool_veto_high_risk") ?? "true").Trim(), "false", StringComparison.OrdinalIgnoreCase);
        foreach (var c in candidates)                                 // 新候选：满足所有启用的入池规则 + 公告硬排雷才入
        {
            var n = Norm(c);
            if (have.Contains(n)) continue;
            if (results.TryGetValue(n, out var f) && AdmitOk(f, rules))
            {
                if (annVetoEnabled)
                {
                    _entryNames.TryGetValue(n, out var candName);
                    var risk = await _annRisk.AssessSymbolAsync(n, candName, lookbackDays: 30, ct);
                    if (risk.VetoRecommended)
                    {
                        var rFlags = string.Join(",", risk.Flags);
                        Change(n, "veto", $"公告红线硬排雷({rFlags})", candName ?? "");
                        Step($"公告硬排雷拦截 {n} {candName ?? ""}（{rFlags}）");
                        continue;
                    }
                }
                var src = potentialCodes.Contains(n) ? "potential" : "auto";
                var ne = await NewEntryAsync(n, src, today); final.Add(ne); have.Add(n);
                Change(n, "add", src == "potential" ? "潜在板块代表股+入池规则通过" : "AI候选+入池规则通过", ne.Name ?? "");
            }
        }

        // 4b) 给最终池标注板块 + 热度（同权重次级优先级用）。板块=DeepSeek 定义。
        foreach (var e in final)
        {
            var n = Norm(e.Symbol);
            if (codeSector.TryGetValue(n, out var sec) && !string.IsNullOrWhiteSpace(sec)) e.Sector = sec;
            e.Heat = (!string.IsNullOrWhiteSpace(e.Sector) && sectorHeat.TryGetValue(e.Sector!, out var ht)) ? ht : 0;
        }

        // 4c) 8 宏观行业桶硬上限防扎堆重排（默认 max_same_bucket=2；0 关闭），将超限同桶标的顺延以便池满优先淘汰。
        int maxSameBucket = int.TryParse(await _settings.GetAsync("pool_max_same_bucket"), out var msb) ? msb : 2;
        if (maxSameBucket > 0)
        {
            var prioritized = final
                .OrderByDescending(p => p.Keep || p.Weight >= 9)
                .ThenByDescending(p => p.Weight)
                .ThenByDescending(p => p.Heat)
                .ThenByDescending(p => p.Score)
                .ToList();
            var (diversified, divNotes) = AnnouncementRiskService.ApplyBucketHardCap(
                prioritized,
                p => p.Sector,
                p => Norm(p.Symbol),
                exemptSelector: p => p.Keep || p.Weight >= 9,
                maxSameBucket: maxSameBucket);
            final = diversified;
            foreach (var note in divNotes) Step(note);
        }

        // 5) 池满淘汰（deepcode「筛选股票池」技能）
        int maxCount = int.TryParse(await _settings.GetAsync("pool_max_count"), out var mc) ? mc : 0;
        if (maxCount > 0 && final.Count > maxCount)
        {
            // weight 9 = 高确信，视同 keep 不被自动淘汰；非固定淘汰候选按「权重升序→(热度升序)→评分升序」
            // 排列，使低权重+冷板块+低盈利者优先被淘汰（同权重下热门板块优先保留）。
            const int W9 = 9;
            int keepCount = final.Count(p => p.Keep || p.Weight >= W9);
            bool heatTie = !string.Equals((await _settings.GetAsync("heat_tiebreak_enabled") ?? "true").Trim(), "false", StringComparison.OrdinalIgnoreCase);
            var nonKeepQ = final.Where(p => !p.Keep && p.Weight < W9).OrderBy(p => p.Weight);
            nonKeepQ = heatTie ? nonKeepQ.ThenBy(p => p.Heat).ThenBy(p => p.Score) : nonKeepQ.ThenBy(p => p.Score);
            var nonKeepFinal = nonKeepQ.ToList();
            int X = Math.Max(0, maxCount - keepCount);
            Step($"池 {final.Count} > 上限 {maxCount}（固定+权重9 {keepCount}）→ 可淘汰 {nonKeepFinal.Count} 只中保留 {X} 只（低权{(heatTie ? "低热" : "")}低盈先淘汰）");
            var dir = await _ds.CliDirAsync();
            try
            {
                Directory.CreateDirectory(dir);
                var listText = string.Join(",", nonKeepFinal.Select(p => Norm(p.Symbol)));
                await File.WriteAllTextAsync(Path.Combine(dir, DeepSeekService.PoolListFileName), listText, Utf8NoBom, ct);
                await File.WriteAllTextAsync(Path.Combine(dir, DeepSeekService.MaxKeepFileName), X.ToString(), Utf8NoBom, ct);
            }
            catch (Exception ex) { Step("写淘汰输入文件失败：" + ex.Message); }

            if (X <= 0)
            {
                foreach (var p in nonKeepFinal) Change(Norm(p.Symbol), "cull", "上限<=固定+权重9，清空可淘汰", p.Name ?? "");
                final = final.Where(p => p.Keep || p.Weight >= W9).ToList();
            }
            else
            {
                HashSet<string>? keepCodes = null;
                if (await _ds.IsCliModeAsync())
                {
                    var prompt = await _ds.BuildCliCullPromptAsync();
                    var jobId = await _ds.StartCliJobAsync("淘汰筛选", today, prompt, DeepSeekService.JobParse.Codes,
                        DeepSeekService.CullResultFileName(today));
                    Step("已触发 deepcode「筛选股票池」，等待结果…");
                    var job = await WaitJobAsync(jobId, ct);
                    if (job is { Ok: true } && job.Codes.Count > 0) keepCodes = job.Codes.Select(Norm).ToHashSet(OIC);
                    else Step("淘汰失败/超时：保留存量不缩减");
                }
                else
                {
                    var r = await _ds.CullAsync(string.Join(",", nonKeepFinal.Select(p => Norm(p.Symbol))), X);
                    if (r.Ok && r.Codes.Count > 0) keepCodes = r.Codes.Select(Norm).ToHashSet(OIC);
                    else Step("淘汰(API)失败：保留存量不缩减");
                }
                if (keepCodes != null)
                {
                    var kept = new List<PoolEntry>();
                    foreach (var p in final)
                    {
                        if (p.Keep || p.Weight >= W9 || keepCodes.Contains(Norm(p.Symbol))) kept.Add(p);
                        else Change(Norm(p.Symbol), "cull", "AI 淘汰未保留", p.Name ?? "");
                    }
                    final = kept;
                    Step($"淘汰后 {final.Count} 只");
                }
            }
        }

        // 5.5) 名称补全 sweep：每次运行扫一遍最终池，凡缺中文名的就补（含 keep 等验证没覆盖到的）。
        //      优先强客户端回报名（权威），缺则回退服务端东财解析。
        int _named = 0;
        foreach (var e in final)
        {
            if (!string.IsNullOrWhiteSpace(e.Name)) continue;
            var n = Norm(e.Symbol);
            if (_entryNames.TryGetValue(n, out var cn) && !string.IsNullOrWhiteSpace(cn)) { e.Name = cn; _named++; continue; }
            try
            {
                var r = await _resolver.ResolveAsync(e.Symbol);
                if (r.Ok && !string.IsNullOrWhiteSpace(r.Name)) { e.Name = r.Name; _named++; }
            }
            catch (Exception ex) { _log.LogWarning(ex, "name sweep failed {sym}", e.Symbol); }
        }
        if (_named > 0) Step($"补全中文名 {_named} 只");

        // 6) 落库 + 同步 股票池.txt
        var count = await _config.SetGlobalPoolAsync(JsonSerializer.Serialize(final), "auto-pool", null, trigger);
        await WritePoolFileAsync(final);
        lock (_gate) _summary = $"完成：池 {count} 只（固定 {final.Count(p => p.Keep)}），本轮变更 {_changes.Count} 项";
        Step("已落库并下发；" + _summary);
        // 持久化本轮入池/移除记录（供「入池/移除记录」页查看；失败不影响主流程）
        try
        {
            List<ChangeRec> snap; lock (_gate) snap = _changes.ToList();
            if (snap.Count > 0)
                await _pcl.InsertManyAsync(today, snap.Select(c =>
                    new PoolChangeLogRepository.Entry(c.Code, c.Name, c.Action, c.Reason, "auto")));
        }
        catch (Exception ex) { _log.LogWarning(ex, "pool_change_log persist failed"); }
    }

    /// <summary>把当前非固定股写入 <cli_work_dir>\股票池.txt（逗号分隔代码）。</summary>
    private async Task WritePoolFileAsync(List<PoolEntry> pool)
    {
        try
        {
            var dir = await _ds.CliDirAsync();
            Directory.CreateDirectory(dir);
            var text = string.Join(",", pool.Where(p => !p.Keep).Select(p => Norm(p.Symbol)));
            await File.WriteAllTextAsync(Path.Combine(dir, DeepSeekService.PoolListFileName), text, Utf8NoBom);
        }
        catch (Exception ex) { Step("写 股票池.txt 失败：" + ex.Message); }
    }

    /// <summary>轮询 CLI 任务到结束（每 4s，最长 ~35 分钟）。</summary>
    private async Task<DeepSeekService.JobInfo?> WaitJobAsync(string jobId, CancellationToken ct)
    {
        for (int i = 0; i < 520 && !ct.IsCancellationRequested; i++)
        {
            try { await Task.Delay(4000, ct); } catch { break; }
            var j = _ds.GetJob(jobId);
            if (j == null) return null;
            if (j.Status != "running") return j;
        }
        return _ds.GetJob(jobId);
    }

    /// <summary>轮询客户端验证回报（每 4s，最长 5 分钟）。返回是否收到。</summary>
    private async Task<bool> WaitValidationAsync(CancellationToken ct)
    {
        for (int i = 0; i < 75 && !ct.IsCancellationRequested; i++)
        {
            try { await Task.Delay(4000, ct); } catch { break; }
            if (_val.Get().ResultTs > 0) return true;
        }
        return _val.Get().ResultTs > 0;
    }

    private static Dictionary<string, Flags> ParseResults(string resultsJson)
    {
        var map = new Dictionary<string, Flags>(OIC);
        try
        {
            if (JsonNode.Parse(string.IsNullOrWhiteSpace(resultsJson) ? "[]" : resultsJson) is JsonArray arr)
                foreach (var n in arr)
                {
                    if (n is null) continue;
                    var sym = n["symbol"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(sym)) continue;
                    map[DeepSeekService.NormalizeCode(sym) ?? sym] = new Flags(
                        TryBool(n["ma_ok"]), TryBool(n["d1_choch_pending"]),
                        TryBool(n["d1_bull_choch"]), TryBool(n["d1_bull_bos"]),
                        TryBool(n["d1_bear_choch"]), TryBool(n["d1_bear_bos"]));
                }
        }
        catch { /* 解析失败 -> 空 */ }
        return map;
    }

    /// <summary>从 server_settings 读入池/出池规则（缺省=旧行为 入池1,3,4 / 出池1,2,4）。</summary>
    private async Task<PoolRules> LoadPoolRulesAsync()
    {
        async Task<bool> B(string k, bool dv) { var v = await _settings.GetAsync(k); return v == null ? dv : string.Equals(v.Trim(), "true", StringComparison.OrdinalIgnoreCase); }
        async Task<string> S(string k, string dv) { var v = await _settings.GetAsync(k); return string.IsNullOrWhiteSpace(v) ? dv : v.Trim(); }
        return new PoolRules(
            await B("pool_entry_ma", true),
            await S("pool_entry_dir_mode", "choch_pending"),
            await B("pool_entry_no_bear", true),
            await B("pool_exit_ma", true),
            await S("pool_exit_bear_mode", "bos"));
    }

    /// <summary>入池：满足所有启用规则（AND）。未知标志保守视为不通过对应闸。</summary>
    private static bool AdmitOk(Flags f, PoolRules r)
    {
        if (r.EntryMa && f.Ma != true) return false;                                  // 规则1 MA5>=MA200
        if (r.EntryDir == "choch_or_bos" && !(f.BullChoch == true || f.BullBos == true)) return false; // 规则2
        if (r.EntryDir == "choch_pending" && f.ChochPending != true) return false;     // 规则3
        if (r.EntryNoBear && (f.BearChoch == true || f.BearBos == true)) return false; // 规则4 无熊CHoCH/BOS
        return true;
    }

    /// <summary>出池触发器命中原因（OR；任一启用且命中即移除）；未命中返回 null。未知标志不触发（保守保留）。</summary>
    private static string? RemoveReason(Flags f, PoolRules r)
    {
        var rs = new List<string>();
        if (r.ExitMa && f.Ma == false) rs.Add("MA5<MA200");                            // 规则2
        if (r.ExitBear == "choch" && f.BearChoch == true) rs.Add("熊CHoCH");            // 规则3
        if (r.ExitBear == "bos" && f.BearBos == true) rs.Add("熊BOS");                  // 规则4
        return rs.Count == 0 ? null : string.Join("+", rs);
    }

    private static string DescribeRules(PoolRules r)
    {
        var inp = new List<string>();
        if (r.EntryMa) inp.Add("MA5>=MA200");
        if (r.EntryDir == "choch_or_bos") inp.Add("牛CHoCH或牛BOS");
        else if (r.EntryDir == "choch_pending") inp.Add("牛CHoCH未BOS");
        if (r.EntryNoBear) inp.Add("无熊CHoCH/BOS");
        var outp = new List<string> { "保留股恒留" };
        if (r.ExitMa) outp.Add("MA5<MA200");
        if (r.ExitBear == "choch") outp.Add("熊CHoCH");
        else if (r.ExitBear == "bos") outp.Add("熊BOS");
        return $"入池[{(inp.Count > 0 ? string.Join("&", inp) : "无")}] 出池[{string.Join("|", outp)}]";
    }

    /// <summary>从客户端验证回报里解析 symbol->name（强客户端权威名称）。</summary>
    private static Dictionary<string, string> ParseNames(string resultsJson)
    {
        var map = new Dictionary<string, string>(OIC);
        try
        {
            if (JsonNode.Parse(string.IsNullOrWhiteSpace(resultsJson) ? "[]" : resultsJson) is JsonArray arr)
                foreach (var n in arr)
                {
                    if (n is null) continue;
                    var sym = n["symbol"]?.GetValue<string>();
                    var nm = n["name"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(sym) || string.IsNullOrWhiteSpace(nm)) continue;
                    map[DeepSeekService.NormalizeCode(sym) ?? sym] = nm!;
                }
        }
        catch { /* 解析失败 -> 空 */ }
        return map;
    }

    private static bool? TryBool(JsonNode? n)
    {
        if (n is null) return null;
        try { return n.GetValue<bool>(); } catch { }
        var s = n.ToString();
        if (bool.TryParse(s, out var b)) return b;
        return null;
    }

    private static string Norm(string? s) => DeepSeekService.NormalizeCode(s ?? "") ?? (s ?? "");
    private static string? Str(IDictionary<string, object> d, string k) => d.TryGetValue(k, out var v) ? v?.ToString() : null;
    private static int ToInt(object o) { try { return Convert.ToInt32(o); } catch { return 0; } }
}
