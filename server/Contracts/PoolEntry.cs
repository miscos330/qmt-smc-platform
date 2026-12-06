using System.Text.Json.Serialization;

namespace XbyFund.Core.Contracts;

/// <summary>
/// 股票池中的一只股票及其单股参数（逐只增删 + 每只独立设置）。池为空数组 = 全市场扫描。
/// 买入最大资金比例% 与 单股资金上限元「二选一」（一个非0另一个为0）。
/// 名称由君智客户端按代码解析后回填/展示。
/// </summary>
public sealed class PoolEntry
{
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";

    /// <summary>股票名称（客户端按代码解析；展示用）。</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }

    /// <summary>权重 0~9（默认 5，人工设置）：越高优先级越高。权重 9 = 高确信，盘前竞价
    /// 允许 9:15 直接以涨停价挂单买入(仍按风险定仓)确保成交；低权低盈用于后续换股淘汰。</summary>
    [JsonPropertyName("weight")] public int Weight { get; set; } = 5;

    /// <summary>买入最大资金比例%（占定仓基数，0~1）。与 max_position_amount 二选一。</summary>
    [JsonPropertyName("max_capital_ratio")] public decimal MaxCapitalRatio { get; set; }

    /// <summary>单股资金上限（元）。与 max_capital_ratio 二选一。</summary>
    [JsonPropertyName("max_position_amount")] public decimal MaxPositionAmount { get; set; }

    /// <summary>最大风险比例%（单股止损亏损上限，与 max_capital_ratio「并行」=按风险定仓再用资金占比封顶）。
    /// 0=跟随全局 per_stock_risk_ratio。自动入池时从全局默认继承。</summary>
    [JsonPropertyName("max_risk_ratio")] public decimal MaxRiskRatio { get; set; }

    /// <summary>自动止盈（触发固定止盈离场）。</summary>
    [JsonPropertyName("auto_tp")] public bool AutoTp { get; set; }

    /// <summary>自动止损。</summary>
    [JsonPropertyName("auto_sl")] public bool AutoSl { get; set; }

    /// <summary>移动止损（保护利润，单股可调）：触发时按 trail_ratio 平掉部分仓位，余下靠卖出/止损信号离场。</summary>
    [JsonPropertyName("auto_trail")] public bool AutoTrail { get; set; }

    /// <summary>移动止损仓位比例%（触发移动止损时平仓的比例），默认 50（半仓移动止损）。</summary>
    [JsonPropertyName("trail_ratio")] public decimal TrailRatio { get; set; } = 50;

    /// <summary>自动做 T（日内高抛低吸），默认关。</summary>
    [JsonPropertyName("auto_t")] public bool AutoT { get; set; }

    /// <summary>自动做 T 仓位%（用于做 T 的持仓比例），默认 50。</summary>
    [JsonPropertyName("t_ratio")] public decimal TRatio { get; set; } = 50;

    /// <summary>加仓（金字塔）：持仓中遇新 BOS 是否继续买入，默认关（不加仓）。</summary>
    [JsonPropertyName("auto_add")] public bool AutoAdd { get; set; }

    /// <summary>允许接管止损（针对人工买入的票，默认关）：开启后人工持仓遇卖出/止损信号即使水下也
    /// 止损离场；默认关=仅盈利型 BOS 跟随止损 + 摆动信号离场，水下不卖。</summary>
    [JsonPropertyName("takeover_stop")] public bool TakeoverStop { get; set; }

    /// <summary>最大加仓次数，默认 3。</summary>
    [JsonPropertyName("max_add_count")] public int MaxAddCount { get; set; } = 3;

    /// <summary>加仓方式：shrink=缩量(上次的一半) / equal=等量(与上次相同) / grow=增量(上次的两倍)，默认 equal。</summary>
    [JsonPropertyName("add_mode")] public string AddMode { get; set; } = "equal";

    /// <summary>大盘日图风控：要求上证 D1 看涨才买入（逐股覆盖账户级），默认开。</summary>
    [JsonPropertyName("gate_mkt_d1")] public bool GateMktD1 { get; set; } = true;

    /// <summary>日图信号风控：要求上证 60m 可买入才买入，默认开。</summary>
    [JsonPropertyName("gate_mkt_buyable")] public bool GateMktBuyable { get; set; } = true;

    /// <summary>个股日图风控：要求个股 D1 看涨状态才买入，默认关。</summary>
    [JsonPropertyName("gate_stock_d1")] public bool GateStockD1 { get; set; }

    /// <summary>均线风控：要求 60m MA_fast > MA_slow 才买入，默认开。</summary>
    [JsonPropertyName("gate_ma")] public bool GateMa { get; set; } = true;

    /// <summary>均线止损：60m MA_fast < MA_slow 则平仓，默认开。</summary>
    [JsonPropertyName("ma_stop")] public bool MaStop { get; set; } = true;

    /// <summary>日图均线风控：要求日图 MA_fast >= MA_slow 才买入(默认 5/200)，默认开。</summary>
    [JsonPropertyName("gate_daily_ma")] public bool GateDailyMa { get; set; } = true;

    /// <summary>摆动信号入场：空仓时把摆动(结构)级牛 CHoCH 作为首个牛 BOS 买入，默认开。</summary>
    [JsonPropertyName("swing_entry")] public bool SwingEntry { get; set; } = true;

    /// <summary>保留（手动锁定）。true=人工固定持有，后期「收盘后智能扫描」自动增删股票池时
    /// 不得移除此项；false=可被自动扫描淘汰。手动添加默认 true，扫描自动加入应置 false。</summary>
    [JsonPropertyName("keep")] public bool Keep { get; set; }

    /// <summary>来源标注：manual=人工 / auto=自动选股入池 / holding=持仓纳入。仅审计/展示用，淘汰判据仍看 keep。</summary>
    [JsonPropertyName("source")] public string? Source { get; set; }

    /// <summary>最近一次 AI 评分（0~10），自动入池时暂存。</summary>
    [JsonPropertyName("score")] public double Score { get; set; }

    /// <summary>入池日期（YYYY-MM-DD）。</summary>
    [JsonPropertyName("added_at")] public string? AddedAt { get; set; }

    /// <summary>所属板块（DeepSeek 每日选股的 board，非 QMT 传统板块）。仅展示/优先级用。</summary>
    [JsonPropertyName("sector")] public string? Sector { get; set; }

    /// <summary>板块热度：该股所属板块在每日选股结果里的重叠度（被选中票数）。同权重时作为次级
    /// 优先级——热度高者优先保留/优先买入/换股时保留。0=冷板块/未知。</summary>
    [JsonPropertyName("heat")] public int Heat { get; set; }
}
