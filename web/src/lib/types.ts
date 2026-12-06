export type UserRole = 'admin' | 'customer' | 'advisor' | 'operator';

export interface AuthMe {
  ok: boolean;
  username: string;
  role: UserRole;
  account?: string;
  csrf_token?: string;
}

export interface GlobalSummary {
  total_asset: number | null;
  online_clients: number;
  total_clients: number;
  pnl_day: number | null;
  pnl_total: number | null;
}

export interface ClientRow {
  client_id: string;
  user_id?: number | null;
  account: string;
  name?: string | null;
  status: string;
  account_status?: string | null;
  client_version?: string | null;
  latency_ms?: number | null;
  authorized: boolean | number;
  running: boolean | number;
  total_asset?: number | null;
  available?: number | null;
  pnl_day?: number | null;
  pnl_total?: number | null;
  pos_count?: number | null;
  last_seen?: number | null;
}

export interface AccountSummaryRow {
  client_id?: string;
  client_name?: string;
  market_value?: number | null;
  net_value?: number | null;
  buy_power?: number | null;
  pnl_total?: number | null;
  pnl_day?: number | null;
  pos_pnl?: number | null;
}

export interface PositionRow {
  client_id?: string;
  client_name?: string;
  symbol: string;
  name?: string | null;
  volume: number;
  can_use_volume: number;
  avg_cost?: number | null;
  price?: number | null;
  market_value?: number | null;
  pnl?: number | null;
  day_pnl?: number | null;
  pnl_pct?: number | null;
  system_managed?: boolean | number;
  sector?: string | null;
}

export interface PositionsDetailResponse {
  accounts: AccountSummaryRow[];
  total: AccountSummaryRow;
  positions: PositionRow[];
}

export interface OrderRow {
  id?: number;
  client_id?: string;
  client_name?: string;
  order_time: number;
  symbol: string;
  stock_name?: string | null;
  name?: string | null;
  side: string;
  origin?: string | null;
  price?: number | null;
  volume?: number | null;
  status?: string | null;
  fee?: number | null;
  note?: string | null;
}

export interface PlanRow {
  plan_id: string;
  client_id: string;
  symbol: string;
  name?: string | null;
  side: 'buy' | 'sell';
  kind: string;
  trigger_dir?: string | null;
  target?: number | null;
  stop?: number | null;
  tier_now?: number;
  qty?: number;
  status: string;
  source?: string | null;
  note?: string | null;
}

export interface SignalRow {
  id?: number;
  client_id?: string;
  symbol: string;
  name?: string | null;
  bar_time: number;
  action: string;
  side: string;
  reason?: string | null;
  blocked_reason?: string | null;
  entry?: number | null;
  sl?: number | null;
  prev_sl?: number | null;
  tp?: number | null;
  qty_ratio?: number | null;
}

export interface ComplianceFleet {
  status: 'ok' | 'warn' | 'critical';
  global_kill_switched: boolean;
  trade_day?: string;
  aggregate: {
    orders_today: number;
    cancels_today: number;
    total_events_today: number;
    cancel_ratio: number;
    sum_peak_per_sec: number;
    blocked_today: number;
    kill_switched_clients?: number;
  };
  limits: {
    per_second_warn: number;
    per_second_hard: number;
    daily_warn: number;
    daily_hard: number;
    cancel_ratio_warn: number;
    cancel_ratio_hard: number;
  };
  clients?: Array<{
    client_id: string;
    orders_today: number;
    cancels_today: number;
    total_events_today: number;
    cancel_ratio: number;
    peak_per_sec: number;
    blocked_today: number;
    kill_switched: boolean;
    status: string;
  }>;
}

export interface PoolEntry {
  symbol: string;
  name?: string;
  weight?: number;
  sector?: string | null;
  heat?: number;
  max_capital_ratio?: number;
  max_position_amount?: number;
  max_risk_ratio?: number;
  auto_tp?: boolean;
  auto_sl?: boolean;
  auto_trail?: boolean;
  trail_ratio?: number;
  auto_t?: boolean;
  t_ratio?: number;
  auto_add?: boolean;
  max_add_count?: number;
  add_mode?: 'shrink' | 'equal' | 'grow';
  takeover_stop?: boolean;
  swing_entry?: boolean;
  added_at?: string;
  keep?: boolean;
}

export interface StrategyParams {
  program_use_ratio: number;
  per_stock_capital_ratio: number;
  per_stock_risk_ratio: number;
  sizing_basis: 'total' | 'available';
  enable_tp: boolean;
  enable_sl: boolean;
  enable_atr_stop: boolean;
  m_atr: number;
  trail_ratio: number;
  bos_add: boolean;
  bos_add_limit: number;
  add_mode: 'shrink' | 'equal' | 'grow';
  gate_mkt_d1: boolean;
  gate_mkt_buyable: boolean;
  gate_stock_d1: boolean;
  gate_ma: boolean;
  ma_stop: boolean;
  ma_fast: number;
  ma_slow: number;
  gate_daily_ma: boolean;
  daily_ma_fast: number;
  daily_ma_slow: number;
  m15_confirm_required: boolean;
  swing_entry: boolean;
  swing_only_stop: boolean;
  swing_only_exit: boolean;
  ict_enabled: boolean;
  exec_premium_pct: number;
  slice_amount: number;
  max_orders_per_sec: number;
  daily_order_hard_limit?: number;
  max_cancel_ratio?: number;
  max_single_order_amount?: number;
  dup_order_cooldown_sec?: number;
  chase_step_pct?: number;
  chase_premium_pct?: number;
  chase_interval_sec?: number;
  chase_max_tries?: number;
  use_margin_financing: boolean;
  reserve_cash: number;
  reserve_financing: number;
  dayt_up_trig: number;
  dayt_dip_trig: number;
  auto_ipo: boolean;
  shooting_star_enabled: boolean;
  shooting_star_ratio: number;
  five_day_high_tiered: boolean;
  ma50_near_pct: number;
  struct_exit_confirm: boolean;
  debug_dump_symbol: string;
}

export interface ReportSummary {
  total_return_amount?: number | null;
  total_return_rate?: number | null;
  avg_return_rate?: number | null;
  win_rate?: number | null;
  sharpe?: number | null;
  max_consec_win?: number;
  max_consec_loss?: number;
  max_trade_gain?: number | null;
  max_trade_loss?: number | null;
  max_drawdown?: number | null;
  round_trips?: number;
  trade_count?: number;
  total_fee?: number | null;
}

export interface EquityPoint {
  bar_time: number;
  total_asset: number;
  pnl_total?: number;
}

export interface CalendarCell {
  key?: string;
  label: string;
  pnl: number;
  rate?: number | null;
}

export interface SymbolPnlRow {
  symbol: string;
  name?: string | null;
  round_trips: number;
  win_rate?: number | null;
  realized_pnl: number;
  unrealized_pnl?: number | null;
  total_pnl: number;
}

export interface MarketOverview {
  ok: boolean;
  symbol: string;
  trend: { action: string; bar_time: number } | null;
  buy_gate: { action: string; bar_time: number } | null;
}

export interface OhlcvBar {
  timestamp: number;
  open: number;
  high: number;
  low: number;
  close: number;
  volume: number;
}

export interface StructureLine {
  kind: string;
  bull: boolean;
  level: number;
  start_ts: number;
  end_ts: number;
  scale: string;
}

export interface ZoneBox {
  type: 'ob' | 'fvg' | string;
  bull: boolean;
  top: number;
  bottom: number;
  start_ts: number;
  end_ts: number;
  active: boolean;
  breaker?: boolean;
}

export interface AtrPoint {
  timestamp: number;
  value: number;
  stop_long: number;
}

export interface MarketBarsResponse {
  ok: boolean;
  symbol: string;
  name: string;
  period: string;
  source: 'qmt_live' | 'public_eastmoney' | 'unavailable';
  source_client?: string | null;
  fetched_at: number;
  msg?: string | null;
  bars: OhlcvBar[];
  structures: StructureLine[];
  obs: ZoneBox[];
  fvgs: ZoneBox[];
  atr: AtrPoint[];
  signals: SignalRow[];
  orders: OrderRow[];
  plans: PlanRow[];
  backtest_signals: Array<{
    seq?: number;
    action: string;
    reason?: string;
    bar_time: number;
    price: number;
    sl?: number | null;
    qty?: number | null;
    round_pnl?: number | null;
  }>;
}

export interface CustomerRow {
  id: number;
  client_id?: string | null;
  username: string;
  real_name?: string | null;
  display_name?: string | null;
  status: string;
  expire_at?: string | null;
  mask_holdings: boolean | number;
}

export interface AnnouncementRow {
  id: number;
  title: string;
  content: string;
  popup: boolean | number;
  enabled: boolean | number;
  updated_at?: number | null;
}

export interface BacktestRunRow {
  run_id: string;
  symbol: string;
  name?: string | null;
  start_date: number;
  end_date: number;
  status: string;
  error?: string | null;
  summary?: string | Record<string, unknown> | null;
  updated_at?: number | null;
}

export interface DayTResponse {
  summary: {
    symbols: number;
    completed: number;
    success: number;
    open: number;
    success_rate?: number | null;
    total_spread: number;
  };
  by_symbol: Array<{
    symbol: string;
    name?: string | null;
    completed: number;
    success: number;
    open: number;
    success_rate?: number | null;
    spread: number;
  }>;
  rounds: Array<{
    symbol: string;
    date?: string;
    kind?: string;
    sell_time?: number;
    sell_price?: number;
    buy_time?: number;
    buy_price?: number;
    qty?: number;
    spread?: number;
    status?: string;
    success?: boolean;
    executed?: boolean;
  }>;
}

export interface LiveEventItem {
  id: string;
  topic: string;
  clientId?: string | null;
  ts: number;
  summary: string;
}
