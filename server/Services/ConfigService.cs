using System.Text.Json;
using XbyFund.Core.Contracts;
using XbyFund.Data.Repositories;

namespace XbyFund.Data.Services;

/// <summary>
/// 配置读取/下发：构建客户端 ConfigDto；admin 改配置→更新+自增版本+入队指令+审计。
/// 股票池为两层：① 全局池（server_settings.global_stock_pool，成员+默认参数，仅 admin）
/// ② 单客户覆盖（client_config.stock_pool，只含被自定义的整只 PoolEntry）。
/// 下发给客户端的「有效池」= 全局成员逐只取参数（有覆盖用覆盖否则全局；覆盖中不在全局的丢弃）。
/// </summary>
public sealed class ConfigService
{
    public const string GlobalPoolKey = "global_stock_pool";

    private readonly ClientRepository _clients;
    private readonly CommandRepository _commands;
    private readonly AuditRepository _audit;
    private readonly SettingsRepository _settings;
    private readonly ReadRepository _read;

    public ConfigService(ClientRepository clients, CommandRepository commands, AuditRepository audit,
        SettingsRepository settings, ReadRepository read)
    {
        _clients = clients; _commands = commands; _audit = audit; _settings = settings; _read = read;
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private static List<PoolEntry> ParsePool(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<List<PoolEntry>>(json!, JsonOpts) ?? new(); }
        catch { return new(); }
    }

    /// <summary>全局池原始 JSON（数组，空则 "[]"）。</summary>
    public async Task<string> GetGlobalPoolJsonAsync()
    {
        var json = await _settings.GetAsync(GlobalPoolKey);
        return string.IsNullOrWhiteSpace(json) ? "[]" : json!;
    }

    public async Task<List<PoolEntry>> GetGlobalPoolAsync() => ParsePool(await GetGlobalPoolJsonAsync());

    /// <summary>某客户的「有效池」= 全局成员逐只合并其覆盖。</summary>
    public async Task<List<PoolEntry>> GetEffectivePoolAsync(string clientId)
    {
        var global = await GetGlobalPoolAsync();
        var cfg = await _clients.GetConfigAsync(clientId);
        return MergeEffective(global, ParsePool(cfg?.StockPool));
    }

    /// <summary>全局成员逐只取参数：有覆盖用覆盖（名称仍取全局），否则全局默认。覆盖中不在全局成员的忽略。</summary>
    private static List<PoolEntry> MergeEffective(List<PoolEntry> global, List<PoolEntry> overrides)
    {
        var ov = new Dictionary<string, PoolEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in overrides)
            if (!string.IsNullOrWhiteSpace(o.Symbol)) ov[o.Symbol] = o;

        var result = new List<PoolEntry>(global.Count);
        foreach (var g in global)
        {
            if (ov.TryGetValue(g.Symbol, out var o))
                result.Add(new PoolEntry
                {
                    Symbol = g.Symbol,
                    Name = g.Name,                       // 名称始终以全局为准
                    MaxCapitalRatio = o.MaxCapitalRatio,
                    MaxPositionAmount = o.MaxPositionAmount,
                    AutoTp = o.AutoTp,
                    AutoSl = o.AutoSl,
                    AutoT = o.AutoT,
                    TRatio = o.TRatio
                });
            else
                result.Add(g);
        }
        return result;
    }

    public async Task<ConfigDto?> BuildConfigDtoAsync(string clientId)
    {
        var cfg = await _clients.GetConfigAsync(clientId);
        if (cfg is null) return null;
        var client = await _clients.GetByIdAsync(clientId);

        var pool = MergeEffective(await GetGlobalPoolAsync(), ParsePool(cfg.StockPool));

        JsonElement sp;
        try { sp = string.IsNullOrEmpty(cfg.StrategyParams) ? JsonDocument.Parse("{}").RootElement : JsonDocument.Parse(cfg.StrategyParams).RootElement; }
        catch { sp = JsonDocument.Parse("{}").RootElement; }

        return new ConfigDto
        {
            Running = cfg.Running,
            CapitalLimit = cfg.CapitalLimit,
            PerStockLimit = cfg.PerStockLimit,
            StockPool = pool,
            NoOrderAfter = cfg.NoOrderAfter,
            OfflinePolicy = cfg.OfflinePolicy,
            StrategyParams = sp,
            Authorized = client?.Authorized ?? false,
            ConfigVersion = cfg.ConfigVersion,
            OwnedSymbols = (await _read.ActiveRoundSymbolsAsync(clientId)).ToList()
        };
    }

    /// <summary>
    /// admin 保存全局池（成员 + 默认参数）：写 server_settings + 给每个客户端 bump config_version
    /// （空更新即 +1，触发其重新拉取有效池）+ 审计。返回成员数。
    /// </summary>
    public async Task<int> SetGlobalPoolAsync(string poolJson, string updatedBy, long? userId, string? ip)
    {
        var parsed = ParsePool(poolJson);
        // 自动去重：同一代码只保留首次出现（忽略大小写/首尾空白），顺序不变。
        // 全局池所有写入路径（手动保存/导入/pool.add/收盘后自动更新）都经此处，故只在这里去重即可。
        var pool = new List<PoolEntry>(parsed.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in parsed)
        {
            var key = (e.Symbol ?? "").Trim().ToUpperInvariant();
            if (key.Length == 0 || !seen.Add(key)) continue;   // 空代码 / 重复 → 丢弃
            pool.Add(e);
        }
        var dupRemoved = parsed.Count - pool.Count;
        var normalized = JsonSerializer.Serialize(pool);   // 规范化，确保是合法 JSON 数组
        await _settings.SetAsync(GlobalPoolKey, normalized);

        var now = NowMs();
        var empty = new ClientConfigUpdate();              // 全 null：不改字段，仅 config_version+1
        foreach (var cl in await _clients.ListAsync())
            await _clients.UpdateConfigAsync(cl.ClientId, empty, updatedBy, now);

        await _audit.LogAsync(userId, null, "set_global_pool",
            JsonSerializer.Serialize(new { count = pool.Count, dup_removed = dupRemoved }), ip);
        return pool.Count;
    }

    /// <summary>
    /// admin 保存某客户的股票池覆盖（只含被自定义的整只）：写 client_config.stock_pool + 自增版本 + 审计。
    /// "[]" = 一键还原全局（清空全部覆盖）。返回新 config_version。
    /// </summary>
    public async Task<int> SaveClientPoolOverrideAsync(string clientId, string overrideJson,
        string updatedBy, long? userId, string? ip)
    {
        var ov = ParsePool(overrideJson);
        var normalized = JsonSerializer.Serialize(ov);
        var now = NowMs();
        var newVersion = await _clients.UpdateConfigAsync(clientId,
            new ClientConfigUpdate { StockPoolJson = normalized }, updatedBy, now);
        await _audit.LogAsync(userId, clientId, "set_client_pool_override",
            JsonSerializer.Serialize(new { version = newVersion, overridden = ov.Count }), ip);
        return newVersion;
    }

    /// <summary>
    /// admin 改配置（资金/风控等，不含股票池）：更新 client_config + 自增版本 + 为每个变更项入队指令 + 审计。
    /// 返回新 config_version。
    /// </summary>
    public async Task<int> ApplyUpdateAsync(string clientId, ClientConfigUpdate u,
        string updatedBy, long? userId, string? ip)
    {
        var now = NowMs();
        var newVersion = await _clients.UpdateConfigAsync(clientId, u, updatedBy, now);

        // 为每个变更项入队指令，供客户端心跳拉取应用
        if (u.Running is { } run)
            await _commands.EnqueueAsync(clientId, "set_running",
                JsonSerializer.Serialize(new { running = run }), updatedBy, now);
        if (u.CapitalLimit is { } cap)
            await _commands.EnqueueAsync(clientId, "set_capital_limit",
                JsonSerializer.Serialize(new { capital_limit = cap }), updatedBy, now);
        if (u.PerStockLimit is { } per)
            await _commands.EnqueueAsync(clientId, "set_per_stock_limit",
                JsonSerializer.Serialize(new { per_stock_limit = per }), updatedBy, now);
        if (u.StrategyParamsJson is { } sp)
            await _commands.EnqueueAsync(clientId, "set_params",
                $"{{\"strategy_params\":{sp}}}", updatedBy, now);

        await _audit.LogAsync(userId, clientId, "update_config",
            JsonSerializer.Serialize(new { version = newVersion, fields = DescribeFields(u) }), ip);
        return newVersion;
    }

    /// <summary>把同一份配置更新应用到「所有客户」（逐个走 ApplyUpdateAsync，含指令入队）。返回客户数。</summary>
    public async Task<int> ApplyUpdateAllAsync(ClientConfigUpdate u,
        string updatedBy, long? userId, string? ip)
    {
        var ids = await _clients.AllClientIdsAsync();
        foreach (var id in ids)
            await ApplyUpdateAsync(id, u, updatedBy, userId, ip);
        return ids.Count;
    }

    private static string[] DescribeFields(ClientConfigUpdate u)
    {
        var f = new List<string>();
        if (u.Running is not null) f.Add("running");
        if (u.CapitalLimit is not null) f.Add("capital_limit");
        if (u.PerStockLimit is not null) f.Add("per_stock_limit");
        if (u.NoOrderAfter is not null) f.Add("no_order_after");
        if (u.OfflinePolicy is not null) f.Add("offline_policy");
        if (u.StrategyParamsJson is not null) f.Add("strategy_params");
        return f.ToArray();
    }
}
