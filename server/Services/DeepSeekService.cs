using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using XbyFund.Core.Options;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

/// <summary>
/// DeepSeek 对话服务（OpenAI 兼容 /chat/completions）。用于自动股票池：
///  - DiscoverAsync(date): 3 段式 prompt（龙虎榜机构净买入Top→概念板块→关联股→打分），
///    返回响应末尾 [..] 内、评分>5 的候选代码（已规范化后缀）。
///  - CullAsync(codes, keepX): 池超上限时，让 AI 从非固定池股里只保留 X 只。
/// 配置（key/base_url/model/联网/深度思考/温度/超时/prompt模板/extra_body）全部读 server_settings，
/// 缺失用默认值。联网/深度思考等不确定的传参，用可配 deepseek_extra_body(JSON) 合并进请求体，
/// 待确认官方 API 规格后填准即可，无需改代码。
/// </summary>
public sealed class DeepSeekService
{
    private readonly SettingsRepository _settings;
    private readonly ServerOptions _opt;
    public string NotifyToken { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public DeepSeekService(SettingsRepository settings, IOptions<ServerOptions>? opt = null)
    {
        _settings = settings;
        _opt = opt?.Value ?? new ServerOptions();
    }

    public bool IsCliRunnerEnabled => _opt.EnableCliRunner;

    public bool VerifyNotifyToken(string? presented)
    {
        if (string.IsNullOrEmpty(presented)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(NotifyToken),
            Encoding.UTF8.GetBytes(presented.Trim()));
    }

    public static string? SafeJoinInDir(string dir, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var clean = Path.GetFileName(fileName.Trim());
        if (string.IsNullOrWhiteSpace(clean) || clean is "." or "..") return null;
        var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                   + Path.DirectorySeparatorChar;
        var combined = Path.GetFullPath(Path.Combine(dir, clean));
        return combined.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? combined : null;
    }

    // 默认值（严禁硬编码真实 API Key；优先读 DB -> 环境变量 DEEPSEEK_API_KEY）
    public const string DefaultKey = "";
    public const string DefaultBaseUrl = "https://api.deepseek.com";
    public const string DefaultModel = "deepseek-v4-pro";   // API model id 必须小写
    public const double DefaultTemperature = 0.3;
    public const int DefaultTimeoutSec = 120;

    // CLI 联网模式（默认由 ServerOptions.EnableCliRunner=false 禁用，防宿主命令执行）
    public const string DefaultMode = "api";                 // api | cli
    public static string DefaultCliDir => Path.Combine(AppContext.BaseDirectory, "deepseek_work");
    public const long DefaultCliMaxBytes = 5L * 1024 * 1024 * 1024;
    public const int DefaultCliTimeoutSec = 1800;
    public const string DefaultCliCommand = "";

    // CLI 更新股票池：触发本机 deepcode 的 daily-stock-screener 技能（"每日选股"），
    // 技能把结果写到工作目录的 "{date}股票扫描结果.txt"（纯逗号分隔6位代码）。
    // 用"每日选股"触发：技能自动定到最近交易日，结果文件按当前系统日期命名（与服务端按今天找文件一致）。
    // 不要带具体日期（market 未开盘时给未来日期会失败；技能会自行校正到上一交易日）。
    public const string DefaultCliDiscoverPrompt = "每日选股";
    public static string SkillResultFileName(string date) => date + "股票扫描结果.txt";

    // CLI 池满淘汰：触发本机 deepcode 的「筛选股票池」技能。技能读 <cli_work_dir>\股票池.txt(当前非固定股) +
    // 最大数量.txt(保留只数 X)，打分选最佳 X 只，写到 "{date}筛选股票池.txt"（纯逗号分隔代码，同 screener 格式）。
    public const string DefaultCliCullPrompt = "筛选股票池";
    public static string CullResultFileName(string date) => date + "筛选股票池.txt";
    // deepcode 技能读取的输入文件名（编排器写入）
    public const string PoolListFileName = "股票池.txt";
    public const string MaxKeepFileName = "最大数量.txt";

    // CLI 潜在板块扫描：触发本机 deepcode 的「潜在板块扫描」技能（用户自建）。技能把结果写到
    // 工作目录的 "潜在板块扫描{yyyyMMdd}.txt"（当日覆盖），每行一个板块：
    //   板块名称,代表股名1,代码1,代表股名2,代码2,代表股名3,代码3   （≤3 代表股，可少于3）。
    public const string DefaultCliSectorScanPrompt = "潜在板块扫描";
    public static string SectorScanResultFileName(string ymd) => "潜在板块扫描" + ymd + ".txt";

    public const string DefaultDiscoverPrompt =
        "请根据{日期}的龙虎榜数据，按机构净买入额排名取前10只股票，并基于这10只股票主要的几个概念板块，" +
        "再各推导2~3只关联股票，得到一个股票池。" +
        "请根据财务情况，财务预期，发展前景，概念前景，技术分析，网络热度，短期利好，短期风险，长期利好，长期风险等方式" +
        "给股票池的股票进行买入等级打分，范围为0-10分。" +
        "最后将所有评分高于5分的股票代码以英文逗号分隔返回，并放在\"[]\"符号中，不要任何其他文字或空格，" +
        "将股票代码放在所有文字最末尾，我会用程序自动获取[]内的股票代码。";

    // 淘汰/筛选模板（用户 2026-06-17 给定）：{清单}=现有非固定股票列表和待加入股票池列表；{X}=用户设置股票池最大值减去固定股票数
    public const string DefaultCullPrompt =
        "请根据财务情况，财务预期，发展前景，概念前景，技术分析，网络热度，短期利好，短期风险，长期利好，长期风险等方式" +
        "给[{清单}]这些股票进行买入等级打分，范围为0-10分。" +
        "然后选出最佳的 {X} 只股票，最后将其放入\"[]\"符号中，不要任何其他文字或空格，" +
        "将最终筛选的股票放在所有文字最末尾，我会用程序自动获取[]内的股票。";

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    // ===== 调用记录（内存环形，WEB 与 WPF 共用同一单例；最多保留 MaxCalls 条，进程重启清空）=====
    public sealed record CallRecord(long Ts, string Kind, string Input, string Model, bool Ok, string Summary, string Raw);
    private readonly object _logLock = new();
    private readonly List<CallRecord> _calls = new();
    private const int MaxCalls = 100;
    private void Record(string kind, string input, bool ok, string model, string summary, string raw)
    {
        var rec = new CallRecord(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), kind, input ?? "", model ?? "", ok, summary ?? "", raw ?? "");
        lock (_logLock) { _calls.Insert(0, rec); if (_calls.Count > MaxCalls) _calls.RemoveAt(_calls.Count - 1); }
    }
    /// <summary>最近 n 条 DeepSeek 调用记录（最新在前）。</summary>
    public IReadOnlyList<CallRecord> RecentCalls(int n = 50)
    {
        lock (_logLock) { return _calls.Take(Math.Max(1, n)).ToList(); }
    }

    // ===== 异步任务（CLI 联网模式：deepcode 深度思考可能很久，不阻塞 HTTP 请求线程）=====
    public enum JobParse { Codes, Score }
    public sealed class JobInfo
    {
        public string Id = "";
        public string Kind = "";
        public string Input = "";
        public string Model = "cli";
        public string Status = "running";   // running | done | error
        public bool Ok;
        public string Raw = "";
        public string? Msg;
        public List<string> Codes = new();
        public List<StockPick> Picks = new();   // 选股记录(新格式含名称/板块/概念/理由)
        public double Score;
        public bool HasScore;
        public long StartTs;
        public long DoneTs;
        public string OutFile = "";
        public string ExpectedFile = "";   // 优先读取的结果文件（如 skill 的 "{date}股票扫描结果.txt"）；空=用 OutFile
        public JobParse Parse;
        public readonly object Gate = new();
    }
    private readonly ConcurrentDictionary<string, JobInfo> _jobs = new();
    private long _jobSeq;

    public JobInfo? GetJob(string id) => _jobs.TryGetValue(id, out var j) ? j : null;
    /// <summary>最近一个仍在运行的 CLI 任务（供 notify 脚本无 id 时回调定位）。</summary>
    public JobInfo? LatestRunningJob()
        => _jobs.Values.Where(j => j.Status == "running").OrderByDescending(j => j.StartTs).FirstOrDefault();

    private async Task<string> S(string key, string dflt)
        => (await _settings.GetAsync(key)) is { Length: > 0 } v ? v : dflt;

    public sealed record AiResult(bool Ok, string Raw, List<string> Codes, string? Msg, string Model, string Prompt);

    /// <summary>当前是否 CLI 联网模式（仅当服务端配置 EnableCliRunner=true 且模式为 cli 时生效）。</summary>
    public async Task<bool> IsCliModeAsync()
        => _opt.EnableCliRunner &&
           string.Equals(await S("deepseek_mode", DefaultMode), "cli", StringComparison.OrdinalIgnoreCase);

    public async Task<string> BuildDiscoverPromptAsync(string date)
        => (await S("deepseek_prompt_discover", DefaultDiscoverPrompt)).Replace("{日期}", date);
    /// <summary>CLI 更新股票池触发语（触发 deepcode 的 daily-stock-screener 技能）。</summary>
    public async Task<string> BuildCliDiscoverPromptAsync(string date)
        => (await S("deepseek_cli_discover_prompt", DefaultCliDiscoverPrompt)).Replace("{日期}", date);
    /// <summary>CLI 池满淘汰触发语（触发 deepcode 的「筛选股票池」技能，读 股票池.txt+最大数量.txt）。</summary>
    public async Task<string> BuildCliCullPromptAsync()
        => await S("deepseek_cli_cull_prompt", DefaultCliCullPrompt);
    /// <summary>CLI 工作目录（编排器写入/读取输入输出文件用）。</summary>
    public async Task<string> CliDirAsync() => await S("deepseek_cli_dir", DefaultCliDir);
    public async Task<string> BuildScorePromptAsync(string code)
        => (await S("deepseek_prompt_score", DefaultScorePrompt)).Replace("{代码}", code);

    /// <summary>自动股票池：发现+打分，返回 [..] 内 >5 分代码（规范化后缀）。</summary>
    public async Task<AiResult> DiscoverAsync(string date)
    {
        var p = await BuildDiscoverPromptAsync(date);
        var r = await RunAsync(p);
        Record("更新股票池", date, r.Ok, r.Model, r.Ok ? $"候选 {r.Codes.Count} 只" : (r.Msg ?? "失败"), r.Raw);
        return r;
    }

    /// <summary>池超上限淘汰：给清单，AI 只保留 X 只，返回保留代码。</summary>
    public async Task<AiResult> CullAsync(string listText, int keepX)
    {
        var p = (await S("deepseek_prompt_cull", DefaultCullPrompt))
                .Replace("{清单}", listText).Replace("{X}", keepX.ToString());
        var r = await RunAsync(p);
        Record("淘汰筛选", $"保留{keepX}只", r.Ok, r.Model, r.Ok ? $"保留 {r.Codes.Count} 只" : (r.Msg ?? "失败"), r.Raw);
        return r;
    }

    public const string DefaultScorePrompt =
        "请根据财务情况，财务预期，发展前景，概念前景，技术分析，网络热度，短期利好，短期风险，长期利好，长期风险等方式" +
        "给股票{代码}进行买入等级打分，范围为0-10分。" +
        "最后将其得分放入\"[]\"符号中，不要任何其他文字或空格，将得分放在所有文字最末尾，我会用程序自动获取[]内的得分。";

    public sealed record ScoreResult(bool Ok, string Raw, double Score, bool HasScore, string? Msg, string Model);

    /// <summary>单只股票买入等级打分(0~10)，解析末尾 [..] 内的分数。</summary>
    public async Task<ScoreResult> ScoreAsync(string code)
    {
        var p = await BuildScorePromptAsync(code);
        var (ok, content, model, msg) = await ChatAsync(p);
        if (!ok) { Record("单股打分", code, false, model, msg ?? "失败", content); return new(false, content, 0, false, msg, model); }
        var (has, sc) = ExtractScore(content);
        Record("单股打分", code, true, model, has ? $"评分 {sc}" : "未解析到评分", content);
        return new(true, content, sc, has, has ? null : "未解析到[]评分", model);
    }

    /// <summary>核心：发一条对话，返回原始文本 + 解析出的代码。</summary>
    public async Task<AiResult> RunAsync(string userPrompt)
    {
        var (ok, content, model, msg) = await ChatAsync(userPrompt);
        if (!ok) return new(false, content, new(), msg, model, userPrompt);
        var codes = ExtractCodes(content);
        return new(true, content, codes, codes.Count > 0 ? null : "未解析到[]代码", model, userPrompt);
    }

    /// <summary>底层对话：组装 OpenAI 兼容请求 → 返回 (是否成功, 内容文本/错误体, 模型, 错误信息)。</summary>
    private async Task<(bool ok, string content, string model, string? msg)> ChatAsync(string userPrompt)
    {
        // 模式分流：cli=调起本机 deepcode 等工具(可联网)；api=直连 DeepSeek HTTP。
        if (string.Equals(await S("deepseek_mode", DefaultMode), "cli", StringComparison.OrdinalIgnoreCase))
            return await ChatViaCliAsync(userPrompt);

        var key = await S("deepseek_api_key", Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY") ?? DefaultKey);
        if (string.IsNullOrWhiteSpace(key))
            return (false, "", DefaultModel, "未配置 DeepSeek API Key（请在管理台或环境变量 DEEPSEEK_API_KEY 设置）");
        var baseUrl = (await S("deepseek_base_url", DefaultBaseUrl)).TrimEnd('/');
        var model = await S("deepseek_model", DefaultModel);
        var tempStr = await S("deepseek_temperature", DefaultTemperature.ToString());
        var toStr = await S("deepseek_timeout_sec", DefaultTimeoutSec.ToString());
        double.TryParse(tempStr, out var temperature);
        if (temperature <= 0) temperature = DefaultTemperature;
        if (!int.TryParse(toStr, out var timeoutSec) || timeoutSec <= 0) timeoutSec = DefaultTimeoutSec;
        var deepThinking = (await S("deepseek_deep_thinking", "true")) == "true";
        // 联网(web_search)：官方 chat/completions 无此参数(联网为 App 功能)。仅作记录；如官方后续提供参数，填入 extra_body 生效。
        var extraBody = await S("deepseek_extra_body", "");   // 不确定参数(JSON对象)，最后合并进请求体可覆盖一切

        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = new[] { new { role = "user", content = userPrompt } },
            ["temperature"] = temperature,   // 思考模式下官方忽略，无害
            ["stream"] = false,
            // V4 思考开关：enabled=深度思考(默认)，disabled=非思考更快更省
            ["thinking"] = new { type = deepThinking ? "enabled" : "disabled" },
        };
        MergeExtra(body, extraBody);

        var reqJson = JsonSerializer.Serialize(body);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/chat/completions");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            req.Content = new StringContent(reqJson, Encoding.UTF8, "application/json");
            using var resp = await Http.SendAsync(req, cts.Token);
            var text = await resp.Content.ReadAsStringAsync(cts.Token);
            if (!resp.IsSuccessStatusCode) return (false, text, model, $"HTTP {(int)resp.StatusCode}");
            return (true, ExtractContent(text), model, null);
        }
        catch (OperationCanceledException) { return (false, "", model, $"超时(>{timeoutSec}s)"); }
        catch (Exception ex) { return (false, "", model, "请求失败:" + ex.Message); }
    }

    /// <summary>CLI 模式：写 prompt 到 txt → 调起本机命令(deepcode 等) → 读结果 txt → 清理目录。</summary>
    private async Task<(bool ok, string content, string model, string? msg)> ChatViaCliAsync(string userPrompt)
    {
        if (!_opt.EnableCliRunner)
            return (false, "", "cli", "cli_runner_disabled_by_server_config（需在 appsettings.json 显式开启 EnableCliRunner）");
        var dir = await S("deepseek_cli_dir", DefaultCliDir);
        // 安全限制：CLI 命令模板仅从本机 ServerOptions 读取，绝不信任 Web 可写配置
        var cmdTemplate = (_opt.CliCommandTemplate ?? "").Trim();
        var toStr = await S("deepseek_cli_timeout_sec", DefaultCliTimeoutSec.ToString());
        if (!int.TryParse(toStr, out var timeoutSec) || timeoutSec <= 0) timeoutSec = DefaultCliTimeoutSec;
        if (string.IsNullOrWhiteSpace(cmdTemplate)) return (false, "", "cli", "未在本机配置 XbyFund:CliCommandTemplate");

        try
        {
            Directory.CreateDirectory(dir);
            // 文件名：日期_随机码，便于读取与归档
            var baseName = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..6];
            var promptFile = Path.Combine(dir, baseName + ".prompt.txt");
            var outFile = Path.Combine(dir, baseName + ".out.txt");
            var scriptFile = Path.Combine(dir, baseName + ".ps1");
            await File.WriteAllTextAsync(promptFile, userPrompt, new UTF8Encoding(false));

            var cmd = cmdTemplate.Replace("{promptfile}", promptFile)
                                 .Replace("{outfile}", outFile)
                                 .Replace("{dir}", dir);
            await File.WriteAllTextAsync(scriptFile, cmd, new UTF8Encoding(false));   // 用 .ps1 避免命令行转义问题

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptFile}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = dir,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using var proc = new Process { StartInfo = psi };
            proc.Start();
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { proc.Kill(true); } catch { } PruneDir(dir); return (false, "", "cli", $"CLI 超时(>{timeoutSec}s)"); }

            var so = await stdoutTask;
            var se = await stderrTask;
            var content = File.Exists(outFile) ? await File.ReadAllTextAsync(outFile) : "";
            if (string.IsNullOrWhiteSpace(content)) content = so;   // 工具未写 outfile 则回退到 stdout
            PruneDir(dir);
            if (string.IsNullOrWhiteSpace(content))
                return (false, string.IsNullOrWhiteSpace(se) ? "(无输出)" : se, "cli", "CLI 无输出(检查命令/outfile)");
            return (true, content, "cli", null);
        }
        catch (Exception ex) { return (false, "", "cli", "CLI 失败:" + ex.Message); }
    }

    /// <summary>CLI 异步任务：写 prompt → 后台调起 deepcode → 立即返回 jobId（不阻塞）。
    /// expectedFileName 非空时（如 skill 的 "{date}股票扫描结果.txt"），优先读该文件而非 {outfile}。</summary>
    public async Task<string> StartCliJobAsync(string kind, string input, string prompt, JobParse parse, string? expectedFileName = null)
    {
        var jobId = "J" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + "_" + System.Threading.Interlocked.Increment(ref _jobSeq);
        var job = new JobInfo { Id = jobId, Kind = kind, Input = input, Parse = parse,
                                StartTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        _jobs[jobId] = job;
        if (!_opt.EnableCliRunner)
        {
            FinalizeJob(job, "", "cli_runner_disabled_by_server_config");
            return jobId;
        }
        var dir = await S("deepseek_cli_dir", DefaultCliDir);
        var cmdTemplate = (_opt.CliCommandTemplate ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cmdTemplate))
        {
            FinalizeJob(job, "", "未在本机配置 XbyFund:CliCommandTemplate");
            return jobId;
        }
        var toStr = await S("deepseek_cli_timeout_sec", DefaultCliTimeoutSec.ToString());
        if (!int.TryParse(toStr, out var timeoutSec) || timeoutSec <= 0) timeoutSec = DefaultCliTimeoutSec;

        string scriptFile, outFile;
        try
        {
            Directory.CreateDirectory(dir);
            var baseName = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..6];
            var promptFile = Path.Combine(dir, baseName + ".prompt.txt");
            outFile = Path.Combine(dir, baseName + ".out.txt");
            scriptFile = Path.Combine(dir, baseName + ".ps1");
            await File.WriteAllTextAsync(promptFile, prompt, new UTF8Encoding(false));
            // {prompt} 行内：PowerShell 单引号字符串，转义内部单引号
            var promptInline = (prompt ?? "").Replace("'", "''");
            var cmd = cmdTemplate.Replace("{prompt}", promptInline)
                                 .Replace("{promptfile}", promptFile)
                                 .Replace("{outfile}", outFile)
                                 .Replace("{dir}", dir);
            await File.WriteAllTextAsync(scriptFile, cmd, new UTF8Encoding(false));
            job.OutFile = outFile;
            if (!string.IsNullOrWhiteSpace(expectedFileName))
                job.ExpectedFile = SafeJoinInDir(dir, expectedFileName) ?? "";
        }
        catch (Exception ex) { FinalizeJob(job, "", "准备失败:" + ex.Message); return jobId; }

        _ = Task.Run(() => RunJobAsync(job, dir, scriptFile, outFile, timeoutSec));
        return jobId;
    }

    public const string AnalyzeFileName = "持仓情况.txt";
    public const string DefaultCliAnalyzePrompt = "分析持仓";

    /// <summary>「分析持仓」：把持仓信息写入 {cli_dir}\持仓情况.txt(覆盖)，再 fire-and-forget 启动本机 deepcode
    /// 触发「分析持仓」技能(技能自行生成 PDF)。不等结果文件、不自动关窗口(PDF 生成需窗口存活)。</summary>
    public async Task<(bool ok, string msg)> AnalyzePositionsAsync(string holdingsText)
    {
        if (!_opt.EnableCliRunner)
            return (false, "cli_runner_disabled_by_server_config（需在 appsettings.json 开启 EnableCliRunner）");
        try
        {
            var dir = await S("deepseek_cli_dir", DefaultCliDir);
            var cmdTemplate = (_opt.CliCommandTemplate ?? "").Trim();
            if (string.IsNullOrWhiteSpace(cmdTemplate))
                return (false, "未在本机配置 XbyFund:CliCommandTemplate");
            var prompt = await S("deepseek_cli_analyze_prompt", DefaultCliAnalyzePrompt);
            Directory.CreateDirectory(dir);
            // 1) 写持仓情况.txt（覆盖）
            await File.WriteAllTextAsync(Path.Combine(dir, AnalyzeFileName), holdingsText, new UTF8Encoding(false));
            // 2) fire-and-forget 启动 deepcode「分析持仓」（可见控制台；不等结果、不杀进程，让其生成 PDF）
            var baseName = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..6];
            var scriptFile = Path.Combine(dir, baseName + ".analyze.ps1");
            var cmd = cmdTemplate.Replace("{prompt}", prompt.Replace("'", "''"))
                                 .Replace("{promptfile}", "").Replace("{outfile}", "").Replace("{dir}", dir);
            await File.WriteAllTextAsync(scriptFile, cmd, new UTF8Encoding(false));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptFile}\"",
                UseShellExecute = true,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Normal,
                WorkingDirectory = dir,
            };
            Process.Start(psi);
            return (true, $"已写 {AnalyzeFileName}（{holdingsText.Split('\n').Length} 行）并触发 deepcode「{prompt}」");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private async Task RunJobAsync(JobInfo job, string dir, string scriptFile, string outFile, int timeoutSec)
    {
        Process? shell = null;
        try
        {
            // deepcode 需真实终端：在可见控制台窗口启动(UseShellExecute=true 分配 TTY)，不重定向、不靠进程退出判定。
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptFile}\"",
                UseShellExecute = true,
                CreateNoWindow = false,
                WindowStyle = ProcessWindowStyle.Normal,
                WorkingDirectory = dir,
            };
            try { shell = Process.Start(psi); }
            catch (Exception ex) { FinalizeJob(job, "", "启动 deepcode 失败:" + ex.Message); PruneDir(dir); return; }

            // 完成判定：轮询"结果文件出现且非空"(skill 在结束时一次性写)。notify 回调可更早收尾(幂等)。
            var deadline = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (long)timeoutSec * 1000;
            var target = !string.IsNullOrWhiteSpace(job.ExpectedFile) ? job.ExpectedFile : outFile;
            while (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < deadline)
            {
                await Task.Delay(4000);
                if (job.Status != "running") { PruneDir(dir); return; }   // notify 已收尾
                try
                {
                    if (File.Exists(target))
                    {
                        var fi = new FileInfo(target);
                        // 必须是本次任务期间新写的、非空文件
                        if (fi.Length > 0 && new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds() >= job.StartTs - 3000)
                        {
                            var content = await File.ReadAllTextAsync(target);
                            if (!string.IsNullOrWhiteSpace(content)) { FinalizeJob(job, content, null); PruneDir(dir); return; }
                        }
                    }
                }
                catch { /* 文件可能正在写，下一轮再试 */ }
            }
            if (job.Status == "running") FinalizeJob(job, "", $"超时(>{timeoutSec}s) 未见结果文件，请确认 deepcode 已答完并写出 {Path.GetFileName(target)}");
            PruneDir(dir);
        }
        catch (Exception ex) { FinalizeJob(job, "", "CLI 失败:" + ex.Message); }
        finally { CloseDeepcode(shell); }   // 每次扫描流程跑完关闭本机 deepcode 窗口(防单实例残留挡下次)
    }

    /// <summary>关闭本次启动的 deepcode：杀掉启动的 powershell 进程树(deepcode/node 为其子进程)，
    /// 兜底再扫一遍名为 deepcode 的残留进程。避免 deepcode 单实例窗口残留挡住下次启动。</summary>
    private void CloseDeepcode(Process? shell)
    {
        try { if (shell != null && !shell.HasExited) shell.Kill(true); } catch { }
        try
        {
            foreach (var p in Process.GetProcessesByName("deepcode"))
                try { p.Kill(true); } catch { } finally { p.Dispose(); }
        }
        catch { }
    }

    /// <summary>deepcode notify 脚本回调：立即读 outfile 收尾该任务（无 id 则取最近运行中的任务）。</summary>
    public async Task<bool> FinalizeJobNowAsync(string? id)
    {
        var job = string.IsNullOrWhiteSpace(id) ? LatestRunningJob() : GetJob(id!);
        if (job is null || job.Status != "running") return false;
        var raw = await ReadJobResultAsync(job);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        FinalizeJob(job, raw, null);
        return true;
    }

    /// <summary>读取任务结果：优先 ExpectedFile（skill 的日期文件），否则 OutFile。</summary>
    private static async Task<string> ReadJobResultAsync(JobInfo job)
    {
        if (!string.IsNullOrWhiteSpace(job.ExpectedFile) && File.Exists(job.ExpectedFile))
            return await File.ReadAllTextAsync(job.ExpectedFile);
        if (File.Exists(job.OutFile)) return await File.ReadAllTextAsync(job.OutFile);
        return "";
    }

    /// <summary>收尾任务：解析(代码/评分) + 记录调用。errMsg 非空且无内容则记为 error。幂等。</summary>
    private void FinalizeJob(JobInfo job, string raw, string? errMsg)
    {
        lock (job.Gate)
        {
            if (job.Status != "running") return;
            job.Raw = raw ?? "";
            if (errMsg != null && string.IsNullOrWhiteSpace(raw))
            {
                job.Ok = false; job.Status = "error"; job.Msg = errMsg;
            }
            else
            {
                job.Ok = true; job.Status = "done";
                if (job.Parse == JobParse.Codes) { job.Picks = ExtractPicks(job.Raw); job.Codes = job.Picks.Select(p => p.Code).ToList(); job.Msg = job.Codes.Count > 0 ? null : "未解析到[]代码"; }
                else { var (h, s) = ExtractScore(job.Raw); job.HasScore = h; job.Score = s; job.Msg = h ? null : "未解析到[]评分"; }
            }
            job.DoneTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
        var summary = job.Ok
            ? (job.Parse == JobParse.Codes ? $"候选 {job.Codes.Count} 只" : (job.HasScore ? $"评分 {job.Score}" : "无评分"))
            : (job.Msg ?? "失败");
        Record(job.Kind, job.Input, job.Ok, "cli", summary, job.Raw);
    }

    /// <summary>目录总大小超上限时，按最旧文件优先删除直至达标。</summary>
    private void PruneDir(string dir)
    {
        try
        {
            var files = new DirectoryInfo(dir).GetFiles().OrderBy(f => f.LastWriteTimeUtc).ToList();
            long total = files.Sum(f => f.Length);
            foreach (var f in files)
            {
                if (total <= DefaultCliMaxBytes) break;
                var len = f.Length;
                try { f.Delete(); total -= len; } catch { }
            }
        }
        catch { /* 清理失败不影响主流程 */ }
    }

    /// <summary>取文本末尾 [..] 内的数字作为评分(0~10)。</summary>
    public static (bool has, double score) ExtractScore(string text)
    {
        if (string.IsNullOrEmpty(text)) return (false, 0);
        var ms = Regex.Matches(text, @"\[([^\[\]]*)\]");
        if (ms.Count == 0) return (false, 0);
        var inner = ms[ms.Count - 1].Groups[1].Value;
        var num = Regex.Match(inner, @"-?\d+(\.\d+)?");
        if (!num.Success) return (false, 0);
        return double.TryParse(num.Value, out var v) ? (true, v) : (false, 0);
    }

    /// <summary>从 OpenAI 兼容响应取 choices[0].message.content。</summary>
    private static string ExtractContent(string respJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(respJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("choices", out var ch) && ch.ValueKind == JsonValueKind.Array && ch.GetArrayLength() > 0)
            {
                var msg = ch[0];
                if (msg.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c))
                    return c.GetString() ?? "";
            }
        }
        catch { /* fall through */ }
        return respJson;   // 解析失败则返回原文，便于排查
    }

    /// <summary>一条选股记录（新格式 deepcode 输出）。旧格式仅 Code 有值，其余空串。</summary>
    public sealed record StockPick(string Code, string Name, string Board, string Concept, string Reason);

    /// <summary>取文本最末尾 [..] 内、逗号分隔的代码，规范化为含 .SH/.SZ/.BJ 后缀。
    /// 兼容新格式（含 | 的「名称|代码|板块|概念|理由」记录）——只取代码部分。</summary>
    public static List<string> ExtractCodes(string text)
    {
        var outp = new List<string>();
        foreach (var p in ExtractPicks(text))
            if (!outp.Contains(p.Code)) outp.Add(p.Code);   // 去重
        return outp;
    }

    /// <summary>解析选股记录。两种格式自适应：
    ///   旧：纯代码，逗号(中/英)分隔；
    ///   新：「名称|代码|板块|概念|理由」，记录间以中文逗号或换行分隔(理由内的英文逗号不当分隔符)。
    /// 有 [] 取最末尾 [] 内；无 [] 则整段。按代码去重(保留先出现的)。</summary>
    public static List<StockPick> ExtractPicks(string text)
    {
        var outp = new List<StockPick>();
        if (string.IsNullOrEmpty(text)) return outp;
        var m = Regex.Matches(text, @"\[([^\[\]]*)\]");
        var inner = m.Count > 0 ? m[m.Count - 1].Groups[1].Value : text;
        var rich = inner.Contains('|');
        // 新格式含 |：记录分隔只用中文逗号/换行(理由里的英文逗号需保留)；旧格式英文逗号也算分隔。
        var seps = rich ? new[] { '，', '\n', '\r' } : new[] { ',', '，', '\n', '\r' };
        var seen = new HashSet<string>();
        foreach (var rec in inner.Split(seps, StringSplitOptions.RemoveEmptyEntries))
        {
            var r = rec.Trim();
            if (r.Length == 0) continue;
            if (r.Contains('|'))
            {
                var f = r.Split('|').Select(x => x.Trim()).ToArray();
                // 标准列序：名称|代码|板块|概念|理由；代码列优先取 f[1]，兜底 f[0]。
                var code = NormalizeCode(f.Length > 1 ? f[1] : "");
                var name = f.Length > 0 ? f[0] : "";
                if (code == null && f.Length > 0)
                {
                    code = NormalizeCode(f[0]);                 // 兜底：代码在首列
                    if (code != null) name = f.Length > 1 ? f[1] : "";
                }
                if (code == null) continue;
                string G(int i) => f.Length > i ? f[i] : "";
                if (seen.Add(code))
                    outp.Add(new StockPick(code, name, G(2), G(3), G(4)));
            }
            else
            {
                var code = NormalizeCode(r);
                if (code != null && seen.Add(code))
                    outp.Add(new StockPick(code, "", "", "", ""));
            }
        }
        return outp;
    }

    /// <summary>规范化代码：取6位数字，补 .SH/.SZ/.BJ；已带后缀则保留。</summary>
    public static string? NormalizeCode(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim().ToUpperInvariant();
        if (Regex.IsMatch(s, @"^\d{6}\.(SH|SZ|BJ)$")) return s;
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (digits.Length != 6) return null;
        var suffix = digits[0] switch { '6' => "SH", '4' or '8' or '9' => "BJ", _ => "SZ" };
        return digits + "." + suffix;
    }

    /// <summary>潜在板块扫描一条：板块 + 一只代表股（规范化代码 + 序号 1..3）。</summary>
    public sealed record SectorScanRow(string Sector, string Name, string Code, int Rank);

    /// <summary>解析「潜在板块扫描」文件文本。每行一个板块：
    /// 板块名称,代表股名1,代码1,代表股名2,代码2,代表股名3,代码3（中/英文逗号；≤3 代表股，可少于3）。
    /// 容错：跳过空行、纯 [] 括号噪声行、无有效代码的行；每板块最多取 3 只。</summary>
    public static List<SectorScanRow> ExtractSectors(string text)
    {
        var outp = new List<SectorScanRow>();
        if (string.IsNullOrWhiteSpace(text)) return outp;
        foreach (var rawLine in text.Replace("\r", "").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("[") || line.StartsWith("//")) continue;
            var parts = line.Split(new[] { '，', ',' }, StringSplitOptions.None)
                            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            if (parts.Count < 3) continue;                 // need sector + >=1 (name,code)
            var sector = parts[0];
            if (string.IsNullOrWhiteSpace(sector)) continue;
            int rank = 0;
            for (int i = 1; i + 1 < parts.Count && rank < 3; i += 2)
            {
                var name = parts[i];
                var code = NormalizeCode(parts[i + 1]);
                if (code == null) continue;                // invalid code -> skip this pair
                rank++;
                outp.Add(new SectorScanRow(sector, name, code, rank));
            }
        }
        return outp;
    }

    /// <summary>结构化多视角投研评估契约（上下文注入 + 代码级风险护栏封顶）。</summary>
    public sealed record StructuredStockEvaluation(
        string Code,
        double Score,
        double RawScore,
        double Confidence,
        string Sector,
        string BullThesis,
        List<string> BearRisks,
        string InvalidationRule,
        bool GuardrailApplied,
        List<string> GuardrailNotes,
        List<string> RiskFlags,
        bool ParsedFromJson);

    /// <summary>构造上下文注入式结构化评分提示词：将真实近 20 日量价统计与公告排雷事实注入上下文，
    /// 要求模型以多视角（多头论据 / 空头风险 / 失效条件）输出严格 JSON，消除纯记忆幻觉。</summary>
    public static string BuildContextGroundedScorePrompt(
        string code,
        string? name,
        IReadOnlyList<XbyFund.Core.Contracts.OhlcvBarDto>? recentBars,
        AnnouncementRiskService.RiskAssessment? risk,
        string? sectorHint = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"你是严谨的 A 股量化投研委员会（基本面 + 量化量价 + 风险控制三视角），请仅基于下方提供的客观事实对标的 {code} {name ?? ""} 做买入等级评估。");
        if (!string.IsNullOrWhiteSpace(sectorHint))
            sb.AppendLine($"- 参考行业/板块：{sectorHint}");

        if (recentBars is { Count: >= 2 })
        {
            var ordered = recentBars.OrderBy(b => b.Timestamp).TakeLast(20).ToList();
            double firstC = ordered[0].Close;
            double lastC = ordered[^1].Close;
            double ret20 = firstC > 0 ? (lastC - firstC) / firstC * 100.0 : 0.0;
            double hi20 = ordered.Max(b => b.High);
            double lo20 = ordered.Min(b => b.Low);
            double avgVol = ordered.Average(b => b.Volume);
            double volRatio = avgVol > 0 ? ordered[^1].Volume / avgVol : 0.0;
            sb.AppendLine($"- 近 {ordered.Count} 根 K 线客观摘要：最新收盘={lastC:F2}，区间涨跌幅={ret20:+0.00;-0.00}%，区间高低=[{lo20:F2}, {hi20:F2}]，末根量比={volRatio:F2}x。");
        }
        else
        {
            sb.AppendLine("- K 线数据：缺失（请降低 confidence 并审慎打分）。");
        }

        if (risk is not null)
        {
            var flagStr = risk.Flags.Count > 0 ? string.Join(", ", risk.Flags) : "无红线命中";
            sb.AppendLine($"- 公告排雷引擎结果（质量={risk.DataQuality}）：风险等级={risk.RiskLevel}，风险分={risk.RiskPoints}/100，标签=[{flagStr}]。");
            foreach (var t in risk.MatchedTitles.Take(5))
                sb.AppendLine($"  * 命中公告：{t}");
        }

        sb.AppendLine("请只输出一个严格 JSON 对象（禁止输出多余说明），字段定义如下：");
        sb.AppendLine("""{"score": 0到10数值, "confidence": 0到1数值, "sector": "所属行业", "bull_thesis": "核心多头逻辑", "bear_risks": ["风险1", "风险2"], "invalidation_rule": "明确的止损或逻辑证伪条件"}""");
        return sb.ToString();
    }

    /// <summary>纯函数解析结构化 JSON 输出并施加确定性代码级护栏：
    /// 若 AnnouncementRiskService 命中高风险红线，无论大模型给出多少分，强制封顶 <= risk.MaxAllowedAiScore。</summary>
    public static StructuredStockEvaluation ParseAndGuardStructuredEvaluation(
        string code,
        string rawContent,
        AnnouncementRiskService.RiskAssessment? risk = null)
    {
        double rawScore = 0.0;
        double confidence = 0.5;
        string sector = "";
        string bull = "";
        var bears = new List<string>();
        string invalidation = "";
        bool parsedJson = false;

        var jsonText = ExtractFirstJsonObject(rawContent);
        if (!string.IsNullOrEmpty(jsonText))
        {
            try
            {
                using var doc = JsonDocument.Parse(jsonText);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    parsedJson = true;
                    if (root.TryGetProperty("score", out var sEl) && sEl.TryGetDouble(out var sc) && double.IsFinite(sc))
                        rawScore = sc;
                    if (root.TryGetProperty("confidence", out var cEl) && cEl.TryGetDouble(out var cf) && double.IsFinite(cf))
                        confidence = cf;
                    if (root.TryGetProperty("sector", out var secEl) && secEl.ValueKind == JsonValueKind.String)
                        sector = secEl.GetString()?.Trim() ?? "";
                    if (root.TryGetProperty("bull_thesis", out var bEl) && bEl.ValueKind == JsonValueKind.String)
                        bull = bEl.GetString()?.Trim() ?? "";
                    if (root.TryGetProperty("invalidation_rule", out var invEl) && invEl.ValueKind == JsonValueKind.String)
                        invalidation = invEl.GetString()?.Trim() ?? "";
                    if (root.TryGetProperty("bear_risks", out var brEl) && brEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in brEl.EnumerateArray())
                        {
                            var txt = item.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(txt)) bears.Add(txt);
                        }
                    }
                }
            }
            catch { parsedJson = false; }
        }

        if (!parsedJson)
        {
            var (has, sc) = ExtractScore(rawContent);
            if (has) rawScore = sc;
            confidence = 0.25;
        }

        rawScore = Math.Round(Math.Clamp(rawScore, 0.0, 10.0), 2);
        confidence = Math.Round(Math.Clamp(confidence, 0.0, 1.0), 3);

        double finalScore = rawScore;
        bool guarded = false;
        var guardNotes = new List<string>();
        var riskFlags = risk is not null ? new List<string>(risk.Flags) : new List<string>();

        if (risk is not null && finalScore > risk.MaxAllowedAiScore)
        {
            finalScore = risk.MaxAllowedAiScore;
            guarded = true;
            guardNotes.Add($"announcement_risk_cap:{risk.RiskLevel}(max={risk.MaxAllowedAiScore:F1})");
        }
        if (string.IsNullOrWhiteSpace(invalidation) && finalScore > 6.0)
        {
            finalScore = Math.Min(finalScore, 6.0);
            guarded = true;
            guardNotes.Add("missing_invalidation_rule_cap(max=6.0)");
        }

        return new StructuredStockEvaluation(
            NormalizeCode(code) ?? code,
            Math.Round(finalScore, 2),
            rawScore,
            confidence,
            sector,
            bull,
            bears,
            invalidation,
            guarded,
            guardNotes,
            riskFlags,
            parsedJson);
    }

    private static string? ExtractFirstJsonObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        int start = text.IndexOf('{');
        if (start < 0) return null;
        int depth = 0;
        bool inStr = false;
        bool esc = false;
        for (int i = start; i < text.Length; i++)
        {
            char ch = text[i];
            if (inStr)
            {
                if (esc) { esc = false; continue; }
                if (ch == '\\') { esc = true; continue; }
                if (ch == '"') inStr = false;
                continue;
            }
            if (ch == '"') inStr = true;
            else if (ch == '{') depth++;
            else if (ch == '}')
            {
                depth--;
                if (depth == 0) return text[start..(i + 1)];
            }
        }
        return null;
    }

    /// <summary>执行上下文注入式结构化打分 + 公告排雷代码级护栏。</summary>
    public async Task<(bool Ok, StructuredStockEvaluation? Eval, string? Msg, string Model, string Raw)> ScoreGroundedAsync(
        string code,
        string? name,
        IReadOnlyList<XbyFund.Core.Contracts.OhlcvBarDto>? recentBars,
        AnnouncementRiskService.RiskAssessment? risk,
        string? sectorHint = null)
    {
        var prompt = BuildContextGroundedScorePrompt(code, name, recentBars, risk, sectorHint);
        var (ok, content, model, msg) = await ChatAsync(prompt);
        if (!ok)
        {
            Record("结构化打分", code, false, model, msg ?? "失败", content);
            return (false, null, msg, model, content);
        }
        var eval = ParseAndGuardStructuredEvaluation(code, content, risk);
        var sum = eval.GuardrailApplied
            ? $"评分 {eval.Score:F1}（原 {eval.RawScore:F1}，护栏触发：{string.Join(",", eval.GuardrailNotes)}）"
            : $"评分 {eval.Score:F1}（置信度 {eval.Confidence:P0}）";
        Record("结构化打分", code, true, model, sum, content);
        return (true, eval, null, model, content);
    }

    private static void MergeExtra(Dictionary<string, object?> body, string extraJson)
    {
        if (string.IsNullOrWhiteSpace(extraJson)) return;
        try
        {
            using var doc = JsonDocument.Parse(extraJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var p in doc.RootElement.EnumerateObject())
                body[p.Name] = p.Value.Clone();   // 覆盖/新增（如 enable_search:true 等待确认的联网参数）
        }
        catch { /* 忽略非法 extra_body */ }
    }
}
