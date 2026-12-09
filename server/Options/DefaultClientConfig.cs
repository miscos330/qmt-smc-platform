namespace XbyFund.Core.Options;

/// <summary>
/// 新建客户端时的默认配置模板（取自策略 §4.1/§4.3 + 用户细化的「二选一」资金模型）。
/// 服务端为权威源，admin 可在控制台/Web 覆盖后下发。
/// </summary>
public static class DefaultClientConfig
{
    public const bool Running = false;                       // 默认停（只扫描不下单）
    public const decimal CapitalLimit = 0m;                   // 程序交易资金上限(元)；默认用占比制故为 0
    public const decimal PerStockLimit = 0m;                  // 旧字段，已弃用（单股改占比制）
    public const string NoOrderAfter = "14:55";
    public const string OfflinePolicy = "keep_until_close";

    /// <summary>默认股票池：空数组 = 全市场扫描。</summary>
    public const string StockPoolJson = "[]";

    /// <summary>
    /// 默认策略参数。资金模型：
    ///  程序级：program_use_ratio%(占总资金) 与 capital_limit元「二选一」，其一非0、另一为0；
    ///  单股级：per_stock_capital_ratio%(仓位上限) 与 per_stock_risk_ratio%(止损亏损上限)「并行」：
    ///    均非0时按风险定仓再用资金占比封顶(可分散)，各自为0=该项关闭，都为0回退默认5%。
    /// 止盈/止损为开关；启用止损时可叠加 ATR 移动止损。
    /// </summary>
    public const string StrategyParamsJson = """
    {
      "program_use_ratio": 100,
      "per_stock_capital_ratio": 5,
      "per_stock_risk_ratio": 0,
      "sizing_basis": "total",
      "enable_tp": true,
      "enable_sl": true,
      "enable_atr_stop": false,
      "m_atr": 2.0,
      "trail_ratio": 50,
      "bos_add": false,
      "bos_add_limit": 3,
      "add_mode": "equal",
      "gate_mkt_d1": true,
      "gate_mkt_buyable": true,
      "gate_stock_d1": false,
      "gate_ma": true,
      "ma_stop": false,
      "ma_fast": 5,
      "ma_slow": 60,
      "gate_daily_ma": true,
      "daily_ma_fast": 5,
      "daily_ma_slow": 200,
      "swing_entry": true,
      "swing_only_stop": true,
      "swing_only_exit": true,
      "ict_enabled": true,
      "debug_dump_symbol": "",

      "struct_exit_confirm": true,
      "price_stale_guard": true,
      "price_stale_pct": 0.05,
      "sess_final_main": "14:54",
      "five_day_high_tiered": true,
      "five_day_lookback": 5,
      "week52_lookback": 250,
      "fvg_mid_entry": true,
      "ma50_near_pct": 0.01,
      "plan_new_high_eps": 0.03,
      "plan_max_days": 5,

      "premarket_enabled": true,
      "session_guard_enabled": true,
      "sess_auction_open": "09:15",
      "sess_auction_price": "09:24",
      "sess_auction_end": "09:25",
      "sess_cont_open": "09:30",
      "sess_am_end": "11:30",
      "sess_pm_open": "13:00",
      "sess_final_scan": "14:55",
      "sess_close": "15:00",
      "auction_premium_pct": 2,
      "auction_confluence_premium_pct": 9.5,
      "auction_revalidate": true,
      "weight_limitup_threshold": 9,
      "fvg_watch_until": "11:30",

      "weight_swap_enabled": true,
      "weight_swap_min_gap": 2,
      "weight_swap_profit_ceil": 5.0,
      "weight_swap_max_age_sec": 7200,

      "exec_premium_pct": 2,
      "slice_amount": 200000,
      "max_orders_per_sec": 150,
      "daily_order_hard_limit": 18000,
      "max_cancel_ratio": 0.80,
      "max_single_order_amount": 0,
      "dup_order_cooldown_sec": 2.0,
      "prot_enabled": true,
      "prot_symbol_sl_cooldown_sec": 86400,
      "prot_sl_guard_count": 3,
      "prot_sl_guard_window_sec": 86400,
      "prot_sl_guard_lock_sec": 86400,
      "prot_max_dd_pct": 0.05,
      "prot_dd_window_sec": 432000,
      "prot_dd_lock_sec": 86400,
      "reverse_repo_enabled": false,
      "reverse_repo_start_hhmm": "14:55",
      "reverse_repo_end_hhmm": "14:59",
      "reverse_repo_buffer": 2000,
      "reverse_repo_min_yield": 1.8,
      "ob_vol_filter": false,
      "ob_vol_min_ratio": 1.0,
      "liq_sweep_boost": true,
      "chase_step_pct": 0.2,
      "chase_premium_pct": 2.0,
      "chase_interval_sec": 3.0,
      "chase_max_tries": 6,
      "use_margin_financing": false,
      "reserve_cash": 0,
      "reserve_financing": 0,
      "dayt_up_trig": 3,
      "dayt_dip_trig": 5,

      "period_main": "1h",
      "period_d1": "1d",
      "period_m15": "15m",
      "ema_fast": 21,
      "ema_mid": 55,
      "ema_slow": 144,
      "swing_length": 50,
      "atr_period": 14,
      "k_break": 0.25,
      "atr_ratio_min": 0.003,
      "atr_ratio_max": 0.06,
      "r_atr": 3.0,
      "resonance_enabled": true,
      "res_peer_min": 2,
      "res_peer_lookback": 20,
      "max_per_sector": 3,
      "max_positions": 20,
      "market_index": "000300",
      "m15_confirm_required": false
    }
    """;
}
