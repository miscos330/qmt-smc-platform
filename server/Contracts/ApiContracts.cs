using System.Text.Json;
using System.Text.Json.Serialization;

namespace XbyFund.Core.Contracts;

/// <summary>统一响应包络（需求 §3.2）：{ ok, code, msg, data }。</summary>
public sealed class ApiEnvelope<T>
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("code")] public int Code { get; set; }
    [JsonPropertyName("msg")] public string Msg { get; set; } = "";
    [JsonPropertyName("data")] public T? Data { get; set; }

    public static ApiEnvelope<T> Success(T data) => new() { Ok = true, Code = 0, Msg = "", Data = data };
    public static ApiEnvelope<T> Fail(int code, string msg) => new() { Ok = false, Code = code, Msg = msg, Data = default };
}

// ---------- register ----------
public sealed class RegisterRequest
{
    [JsonPropertyName("account")] public string Account { get; set; } = "";
    [JsonPropertyName("trading_password")] public string TradingPassword { get; set; } = "";
    [JsonPropertyName("client_type")] public string ClientType { get; set; } = "autonomous";
    [JsonPropertyName("client_version")] public string? ClientVersion { get; set; }
    [JsonPropertyName("host_info")] public string? HostInfo { get; set; }
    [JsonPropertyName("capabilities")] public List<string>? Capabilities { get; set; }
}

public sealed class RegisterResponse
{
    [JsonPropertyName("client_id")] public string ClientId { get; set; } = "";
    [JsonPropertyName("authorized")] public bool Authorized { get; set; }
    [JsonPropertyName("account_status")] public string AccountStatus { get; set; } = "active";
    [JsonPropertyName("expire_at")] public long? ExpireAt { get; set; }
    [JsonPropertyName("config_version")] public int ConfigVersion { get; set; }
    [JsonPropertyName("config")] public ConfigDto? Config { get; set; }
    [JsonPropertyName("server_time")] public long ServerTime { get; set; }
}

/// <summary>下发给客户端的完整配置（需求 §2.4）。</summary>
public sealed class ConfigDto
{
    [JsonPropertyName("running")] public bool Running { get; set; }
    [JsonPropertyName("capital_limit")] public decimal CapitalLimit { get; set; }
    [JsonPropertyName("per_stock_limit")] public decimal PerStockLimit { get; set; }
    /// <summary>下发给客户端的「有效股票池」= 全局成员逐只取参数（有该客户覆盖用覆盖，否则用全局默认）。空=全市场扫描。</summary>
    [JsonPropertyName("stock_pool")] public List<PoolEntry> StockPool { get; set; } = new();
    [JsonPropertyName("no_order_after")] public string NoOrderAfter { get; set; } = "14:55";
    [JsonPropertyName("offline_policy")] public string OfflinePolicy { get; set; } = "keep_until_close";
    [JsonPropertyName("strategy_params")] public System.Text.Json.JsonElement StrategyParams { get; set; }
    [JsonPropertyName("authorized")] public bool Authorized { get; set; }
    [JsonPropertyName("config_version")] public int ConfigVersion { get; set; }
    /// <summary>当前有 active 策略回合的票（本回合策略下单/持有）。客户端合并进 _owned → 默认自动止损。</summary>
    [JsonPropertyName("owned_symbols")] public List<string> OwnedSymbols { get; set; } = new();
}

// ---------- heartbeat ----------
public sealed class HeartbeatRequest
{
    [JsonPropertyName("running")] public bool Running { get; set; }
    [JsonPropertyName("authorized_local")] public bool AuthorizedLocal { get; set; }
    [JsonPropertyName("offline")] public bool Offline { get; set; }
    [JsonPropertyName("scanned")] public int Scanned { get; set; }
    [JsonPropertyName("hits")] public int Hits { get; set; }
    [JsonPropertyName("positions")] public int Positions { get; set; }
    [JsonPropertyName("total_asset")] public decimal TotalAsset { get; set; }
    [JsonPropertyName("available")] public decimal Available { get; set; }
    [JsonPropertyName("pnl_day")] public decimal PnlDay { get; set; }
    [JsonPropertyName("pnl_total")] public decimal PnlTotal { get; set; }
    [JsonPropertyName("last_bar_time")] public long LastBarTime { get; set; }
    /// <summary>客户端自测的上一次请求往返延迟(ms)，用于"延迟"列展示真实 RTT（非心跳陈旧度）。</summary>
    [JsonPropertyName("rtt_ms")] public long RttMs { get; set; }
    /// <summary>可选：客户端上报的 2025-07-07 程序化交易合规计数快照。</summary>
    [JsonPropertyName("compliance")] public ComplianceReport? Compliance { get; set; }
    /// <summary>可选：客户端上报的动态策略熔断保护状态（连亏/回撤锁仓）。</summary>
    [JsonPropertyName("protections")] public ProtectionReport? Protections { get; set; }
}

public sealed class ComplianceReport
{
    [JsonPropertyName("orders_today")] public int OrdersToday { get; set; }
    [JsonPropertyName("cancels_today")] public int CancelsToday { get; set; }
    [JsonPropertyName("peak_per_sec")] public int PeakPerSec { get; set; }
    [JsonPropertyName("blocked_today")] public int BlockedToday { get; set; }
    [JsonPropertyName("kill_switched")] public bool KillSwitched { get; set; }
}

public sealed class ProtectionReport
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("global_locked")] public bool GlobalLocked { get; set; }
    [JsonPropertyName("global_lock_reason")] public string GlobalLockReason { get; set; } = "";
    [JsonPropertyName("global_lock_until")] public long GlobalLockUntil { get; set; }
    [JsonPropertyName("symbol_locks")] public int SymbolLocks { get; set; }
    [JsonPropertyName("recent_sl_count")] public int RecentSlCount { get; set; }
    [JsonPropertyName("rolling_drawdown_pct")] public double RollingDrawdownPct { get; set; }
    [JsonPropertyName("blocked_entries")] public int BlockedEntries { get; set; }
}

public sealed class HeartbeatResponse
{
    [JsonPropertyName("config_version")] public int ConfigVersion { get; set; }
    [JsonPropertyName("authorized")] public bool Authorized { get; set; }
    [JsonPropertyName("account_status")] public string AccountStatus { get; set; } = "active";
    [JsonPropertyName("server_time")] public long ServerTime { get; set; }
    [JsonPropertyName("commands")] public List<CommandDto> Commands { get; set; } = new();
}

public sealed class CommandDto
{
    [JsonPropertyName("cmd_id")] public string CmdId { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("payload")] public System.Text.Json.JsonElement Payload { get; set; }
}

// ---------- scan ----------
public sealed class ScanReport
{
    [JsonPropertyName("bar_time")] public long BarTime { get; set; }
    [JsonPropertyName("scanned")] public int Scanned { get; set; }
    [JsonPropertyName("items")] public List<System.Text.Json.JsonElement> Items { get; set; } = new();
}

// ---------- signals ----------
public sealed class SignalsReport
{
    [JsonPropertyName("bar_time")] public long BarTime { get; set; }
    [JsonPropertyName("signals")] public List<SignalDto> Signals { get; set; } = new();
}

public sealed class SignalDto
{
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("side")] public string Side { get; set; } = "buy";
    // 动作分类信号流（每条带自身 bar_time + 跟单等比例字段）。
    [JsonPropertyName("action")] public string? Action { get; set; }
    [JsonPropertyName("bar_time")] public long BarTime { get; set; }
    [JsonPropertyName("qty")] public int Qty { get; set; }
    [JsonPropertyName("qty_ratio")] public decimal? QtyRatio { get; set; }
    [JsonPropertyName("base_total")] public decimal? BaseTotal { get; set; }
    [JsonPropertyName("base_avail")] public decimal? BaseAvail { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("entry")] public decimal? Entry { get; set; }
    [JsonPropertyName("sl")] public decimal? Sl { get; set; }
    [JsonPropertyName("prev_sl")] public decimal? PrevSl { get; set; }
    [JsonPropertyName("tp")] public decimal? Tp { get; set; }
    [JsonPropertyName("no_tp")] public bool NoTp { get; set; }
    [JsonPropertyName("atr")] public decimal? Atr { get; set; }
    [JsonPropertyName("executed")] public bool Executed { get; set; }
    [JsonPropertyName("order_ref")] public string? OrderRef { get; set; }
    [JsonPropertyName("blocked_reason")] public string? BlockedReason { get; set; }
    [JsonPropertyName("source_client_id")] public string? SourceClientId { get; set; }
}

// ---------- positions ----------
public sealed class PositionsReport
{
    [JsonPropertyName("bar_time")] public long BarTime { get; set; }
    [JsonPropertyName("positions")] public List<PositionDto> Positions { get; set; } = new();
}

public sealed class PositionDto
{
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("volume")] public int Volume { get; set; }
    [JsonPropertyName("can_use_volume")] public int CanUseVolume { get; set; }
    [JsonPropertyName("avg_cost")] public decimal? AvgCost { get; set; }
    [JsonPropertyName("price")] public decimal? Price { get; set; }
    [JsonPropertyName("market_value")] public decimal? MarketValue { get; set; }
    [JsonPropertyName("pnl")] public decimal? Pnl { get; set; }
    [JsonPropertyName("pnl_pct")] public decimal? PnlPct { get; set; }
    [JsonPropertyName("day_pnl")] public decimal? DayPnl { get; set; }
    [JsonPropertyName("open_date")] public string? OpenDate { get; set; }   // 开仓日期 YYYYMMDD（持仓天数用）
    [JsonPropertyName("system_managed")] public bool SystemManaged { get; set; }  // true=策略买入(自动管止损) / false=人工买入(可选接管止损)
    [JsonPropertyName("round_active")] public bool RoundActive { get; set; }       // true=本回合策略仍持有该股(已记录策略下单)
}

// ---------- account ----------
public sealed class AccountReport
{
    [JsonPropertyName("bar_time")] public long BarTime { get; set; }
    [JsonPropertyName("total_asset")] public decimal TotalAsset { get; set; }
    [JsonPropertyName("available")] public decimal Available { get; set; }
    // double (not decimal) so a stray broker DBL_MAX (1.79e308) still binds instead of
    // failing the whole /account POST; clamped to a sane range before the SQL insert.
    [JsonPropertyName("buy_power")] public double BuyPower { get; set; }
    [JsonPropertyName("market_value")] public decimal MarketValue { get; set; }
    [JsonPropertyName("pnl_day")] public decimal PnlDay { get; set; }
    [JsonPropertyName("pnl_total")] public decimal PnlTotal { get; set; }
}

// ---------- orders ----------
public sealed class OrdersReport
{
    [JsonPropertyName("orders")] public List<OrderDto> Orders { get; set; } = new();
}

public sealed class OrderDto
{
    [JsonPropertyName("order_ref")] public string OrderRef { get; set; } = "";
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
    [JsonPropertyName("name")] public string? Name { get; set; }   // 股票中文名（客户端回报）
    [JsonPropertyName("side")] public string Side { get; set; } = "buy";
    [JsonPropertyName("price")] public decimal? Price { get; set; }
    [JsonPropertyName("volume")] public int Volume { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "submitted";
    [JsonPropertyName("order_time")] public long? OrderTime { get; set; }
    [JsonPropertyName("fill_time")] public long? FillTime { get; set; }
    [JsonPropertyName("fill_price")] public decimal? FillPrice { get; set; }
    [JsonPropertyName("fill_volume")] public int FillVolume { get; set; }
    [JsonPropertyName("fee")] public decimal Fee { get; set; }
    [JsonPropertyName("origin")] public string Origin { get; set; } = "self";
    [JsonPropertyName("note")] public string? Note { get; set; }   // 失败原因等备注（出信号未成交时）
    [JsonPropertyName("order_sysid")] public string? OrderSysid { get; set; }  // 券商订单编号(m_strOrderSysID)；策略买单→开/续回合
    [JsonPropertyName("strategy")] public bool Strategy { get; set; }          // 券商成交回报 remark='XBY' = 策略单
}

// ---------- plans (续220 计划任务：客户端镜像上行) ----------
public sealed class PlansReport
{
    [JsonPropertyName("plans")] public List<PlanUpsertDto> Plans { get; set; } = new();
}

public sealed class PlanUpsertDto
{
    [JsonPropertyName("plan_id")] public string PlanId { get; set; } = "";
    [JsonPropertyName("symbol")] public string? Symbol { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("side")] public string Side { get; set; } = "buy";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";   // dfvg/hfvg/ma50/manual_confirm/price/star_sell
    [JsonPropertyName("qty")] public int Qty { get; set; }
    [JsonPropertyName("tier_now")] public decimal? TierNow { get; set; }
    [JsonPropertyName("target")] public decimal? Target { get; set; }
    [JsonPropertyName("stop")] public decimal? Stop { get; set; }
    [JsonPropertyName("trigger_dir")] public string? TriggerDir { get; set; }  // le/ge
    [JsonPropertyName("fvg_source")] public string? FvgSource { get; set; }    // day/1h/ma50
    [JsonPropertyName("is_52w")] public int Is52w { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "pending";
    [JsonPropertyName("source")] public string Source { get; set; } = "auto";  // auto/user
    [JsonPropertyName("note")] public string? Note { get; set; }
    [JsonPropertyName("created_at")] public long CreatedAt { get; set; }
    [JsonPropertyName("updated_at")] public long UpdatedAt { get; set; }
}

// ---------- backtest (single-stock, by date range) ----------
public sealed class BacktestResultReport
{
    [JsonPropertyName("run_id")] public string RunId { get; set; } = "";
    [JsonPropertyName("job_id")] public string? JobId { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "done";   // done|failed
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("summary")] public JsonElement? Summary { get; set; }      // 回合盈亏汇总 JSON
    [JsonPropertyName("signals")] public List<BacktestSignalDto> Signals { get; set; } = new();
}

public sealed class BacktestSignalDto
{
    [JsonPropertyName("seq")] public int Seq { get; set; }
    [JsonPropertyName("action")] public string Action { get; set; } = "";
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("bar_time")] public long BarTime { get; set; }
    [JsonPropertyName("price")] public decimal? Price { get; set; }
    [JsonPropertyName("sl")] public decimal? Sl { get; set; }
    [JsonPropertyName("qty")] public int Qty { get; set; }
    [JsonPropertyName("fraction")] public decimal? Fraction { get; set; }
    [JsonPropertyName("round_pnl")] public decimal? RoundPnl { get; set; }
}

// ---------- logs ----------
public sealed class LogsReport
{
    [JsonPropertyName("logs")] public List<LogDto> Logs { get; set; } = new();
}

public sealed class LogDto
{
    [JsonPropertyName("level")] public string? Level { get; set; }
    [JsonPropertyName("tag")] public string? Tag { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("ts")] public long Ts { get; set; }
}

// ---------- ack ----------
public sealed class AckRequest
{
    [JsonPropertyName("results")] public List<AckResult> Results { get; set; } = new();
}

public sealed class AckResult
{
    [JsonPropertyName("cmd_id")] public string CmdId { get; set; } = "";
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("msg")] public string? Msg { get; set; }
}
