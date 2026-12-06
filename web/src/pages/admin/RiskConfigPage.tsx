import React, { useEffect, useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Save, Shield, ShieldCheck, ShieldOff, Snowflake, Sparkles, GitCompare } from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { truthy } from '@/lib/format';
import type { ClientRow, StrategyParams } from '@/lib/types';
import { Badge, Button, Card, Modal, Switch } from '@/components/ui/Primitives';

const RISK_ALL = '__all__';
const RISK_DEFAULT = '__default__';

interface FullConfigState {
  running: boolean;
  capital_limit: number;
  no_order_after: string;
  offline_policy: string;
  sp: StrategyParams;
}

const DEFAULT_SP: StrategyParams = {
  program_use_ratio: 100,
  per_stock_capital_ratio: 10,
  per_stock_risk_ratio: 0,
  sizing_basis: 'total',
  enable_tp: true,
  enable_sl: true,
  enable_atr_stop: true,
  m_atr: 2,
  trail_ratio: 50,
  bos_add: false,
  bos_add_limit: 3,
  add_mode: 'equal',
  gate_mkt_d1: true,
  gate_mkt_buyable: true,
  gate_stock_d1: false,
  gate_ma: true,
  ma_stop: false,
  ma_fast: 5,
  ma_slow: 60,
  gate_daily_ma: true,
  daily_ma_fast: 5,
  daily_ma_slow: 200,
  m15_confirm_required: false,
  swing_entry: true,
  swing_only_stop: true,
  swing_only_exit: true,
  ict_enabled: true,
  exec_premium_pct: 2,
  slice_amount: 200000,
  max_orders_per_sec: 150,
  daily_order_hard_limit: 18000,
  max_cancel_ratio: 0.8,
  max_single_order_amount: 0,
  dup_order_cooldown_sec: 2,
  chase_step_pct: 0.2,
  chase_premium_pct: 2,
  chase_interval_sec: 3,
  chase_max_tries: 6,
  use_margin_financing: false,
  reserve_cash: 0,
  reserve_financing: 0,
  dayt_up_trig: 3,
  dayt_dip_trig: 5,
  auto_ipo: false,
  shooting_star_enabled: true,
  shooting_star_ratio: 1.5,
  five_day_high_tiered: true,
  ma50_near_pct: 0.01,
  struct_exit_confirm: true,
  debug_dump_symbol: '',
};

const PRESETS: Record<string, { label: string; desc: string; patch: Partial<StrategyParams> }> = {
  conservative: {
    label: '保守防守',
    desc: '60% 仓位上限 · 单股 5% · 全风控闸开启 · 关闭加仓',
    patch: {
      program_use_ratio: 60,
      per_stock_capital_ratio: 5,
      per_stock_risk_ratio: 2,
      gate_mkt_d1: true,
      gate_mkt_buyable: true,
      gate_stock_d1: true,
      gate_ma: true,
      gate_daily_ma: true,
      bos_add: false,
      enable_sl: true,
      enable_atr_stop: true,
      m_atr: 1.8,
      use_margin_financing: false,
    },
  },
  balanced: {
    label: '均衡标准',
    desc: '100% 仓位上限 · 单股 10% · 大盘与均线闸开启',
    patch: {
      program_use_ratio: 100,
      per_stock_capital_ratio: 10,
      per_stock_risk_ratio: 3,
      gate_mkt_d1: true,
      gate_mkt_buyable: true,
      gate_stock_d1: false,
      gate_ma: true,
      gate_daily_ma: true,
      bos_add: false,
      enable_sl: true,
      enable_atr_stop: true,
      m_atr: 2.0,
      use_margin_financing: false,
    },
  },
  aggressive: {
    label: '进取进攻',
    desc: '单股 20% · 允许缩量加仓 2 次 · 放宽个股 D1',
    patch: {
      program_use_ratio: 100,
      per_stock_capital_ratio: 20,
      per_stock_risk_ratio: 5,
      gate_mkt_d1: true,
      gate_mkt_buyable: true,
      gate_stock_d1: false,
      gate_ma: true,
      gate_daily_ma: false,
      bos_add: true,
      bos_add_limit: 2,
      add_mode: 'shrink',
      m_atr: 2.5,
    },
  },
};

const FIELD_LABELS: Record<string, string> = {
  running: '自动运行开关',
  capital_limit: '资金绝对上限(元)',
  no_order_after: '收盘禁单时刻',
  offline_policy: '失联策略',
  program_use_ratio: '程序用资占比(%)',
  per_stock_capital_ratio: '单股仓位占比(%)',
  per_stock_risk_ratio: '单股风险占比(%)',
  sizing_basis: '定仓基数',
  enable_tp: '启用止盈',
  enable_sl: '启用止损',
  enable_atr_stop: 'ATR 移动止损',
  m_atr: 'ATR 倍数',
  trail_ratio: '移动止损平仓比例(%)',
  bos_add: '允许持仓加仓',
  bos_add_limit: '最大加仓次数',
  add_mode: '加仓方式',
  gate_mkt_d1: '大盘 D1 看涨闸',
  gate_mkt_buyable: '大盘 60m 可买闸',
  gate_stock_d1: '个股 D1 看涨闸',
  gate_ma: '60m 均线闸',
  ma_stop: '均线止损',
  ma_fast: '60m 均线短周期',
  ma_slow: '60m 均线长周期',
  gate_daily_ma: '日图均线闸',
  daily_ma_fast: '日图均线短周期',
  daily_ma_slow: '日图均线长周期',
  m15_confirm_required: '15m 确认闸',
  swing_entry: '摆动信号入场',
  swing_only_stop: '摆动入场仅摆动止损',
  swing_only_exit: '摆动入场仅摆动离场',
  ict_enabled: 'ICT 价格行为信号',
  exec_premium_pct: '下单溢价上限(%)',
  slice_amount: '分笔拆单阈值(元)',
  max_orders_per_sec: '每秒报单上限',
  daily_order_hard_limit: '每日报撤硬限',
  max_cancel_ratio: '追单撤单率上限',
  max_single_order_amount: '单笔金额上限(元)',
  dup_order_cooldown_sec: '重复信号冷却(秒)',
  chase_step_pct: '自适应追单步长(%)',
  chase_premium_pct: '追单最大偏离(%)',
  chase_interval_sec: '追单重试间隔(秒)',
  chase_max_tries: '最大追单次数',
  use_margin_financing: '启用融资买入力',
  reserve_cash: '预留现金(元)',
  reserve_financing: '预留融资(元)',
  dayt_up_trig: '做T高抛触发(%)',
  dayt_dip_trig: '做T低吸触发(%)',
  auto_ipo: '自动打新',
  shooting_star_enabled: '流星线离场',
  shooting_star_ratio: '流星线上影倍数',
  five_day_high_tiered: '5日高位 FVG 分层',
  ma50_near_pct: 'MA50 贴近容差',
  struct_exit_confirm: '结构离场确认',
  debug_dump_symbol: '调试导出标的',
};

function mergeSp(raw?: Partial<StrategyParams>): StrategyParams {
  return { ...DEFAULT_SP, ...(raw || {}) };
}

const Field: React.FC<{ label: string; hint?: string; children: React.ReactNode }> = ({ label, hint, children }) => (
  <div className="flex items-center justify-between gap-3 py-1.5 border-b border-[var(--border)]/45 last:border-0">
    <div className="min-w-0">
      <div className="text-xs font-medium text-[var(--ink)]">{label}</div>
      {hint && <div className="text-[10.5px] text-[var(--ink-faint)] leading-tight">{hint}</div>}
    </div>
    <div className="shrink-0">{children}</div>
  </div>
);

export const RiskConfigPage: React.FC = () => {
  const qc = useQueryClient();
  const [target, setTarget] = useState<string>(RISK_ALL);
  const [origin, setOrigin] = useState<FullConfigState | null>(null);
  const [form, setForm] = useState<FullConfigState>({
    running: false,
    capital_limit: 0,
    no_order_after: '14:55',
    offline_policy: 'keep_until_close',
    sp: { ...DEFAULT_SP },
  });
  const [diffOpen, setDiffOpen] = useState(false);
  const [saving, setSaving] = useState(false);

  const { data: clients = [], refetch: refetchClients } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
  });

  const curClient = useMemo(() => clients.find((c) => c.client_id === target), [clients, target]);

  useEffect(() => {
    let active = true;
    const load = async () => {
      try {
        if (target === RISK_ALL || target === RISK_DEFAULT) {
          const cfg = await getJson<{ capital_limit?: number; strategy_params?: Partial<StrategyParams> }>('api/web/defaultconfig');
          if (!active) return;
          const next: FullConfigState = {
            running: false,
            capital_limit: Number(cfg.capital_limit ?? 0),
            no_order_after: '14:55',
            offline_policy: 'keep_until_close',
            sp: mergeSp(cfg.strategy_params),
          };
          setOrigin(next);
          setForm(next);
        } else {
          const cfg = await getJson<{
            ok: boolean;
            running?: boolean | number;
            capital_limit?: number;
            no_order_after?: string;
            offline_policy?: string;
            strategy_params?: Partial<StrategyParams>;
          }>(`api/web/clientconfig?clientId=${encodeURIComponent(target)}`);
          if (!active || !cfg.ok) return;
          const next: FullConfigState = {
            running: truthy(cfg.running),
            capital_limit: Number(cfg.capital_limit ?? 0),
            no_order_after: cfg.no_order_after || '14:55',
            offline_policy: cfg.offline_policy || 'keep_until_close',
            sp: mergeSp(cfg.strategy_params),
          };
          setOrigin(next);
          setForm(next);
        }
      } catch (ex) {
        toast.error(ex instanceof Error ? ex.message : '读取配置失败');
      }
    };
    void load();
    return () => {
      active = false;
    };
  }, [target]);

  const setSp = <K extends keyof StrategyParams>(k: K, v: StrategyParams[K]) =>
    setForm((f) => ({ ...f, sp: { ...f.sp, [k]: v } }));

  const diffs = useMemo(() => {
    if (!origin) return [];
    const list: Array<{ key: string; label: string; before: string; after: string }> = [];
    const pushIf = (key: string, a: unknown, b: unknown) => {
      const sa = String(a ?? '');
      const sb = String(b ?? '');
      if (sa !== sb) list.push({ key, label: FIELD_LABELS[key] || key, before: sa, after: sb });
    };
    if (target !== RISK_ALL && target !== RISK_DEFAULT) pushIf('running', origin.running, form.running);
    pushIf('capital_limit', origin.capital_limit, form.capital_limit);
    if (target !== RISK_DEFAULT) {
      pushIf('no_order_after', origin.no_order_after, form.no_order_after);
      pushIf('offline_policy', origin.offline_policy, form.offline_policy);
    }
    for (const k of Object.keys(DEFAULT_SP) as Array<keyof StrategyParams>) {
      pushIf(k, origin.sp[k], form.sp[k]);
    }
    return list;
  }, [origin, form, target]);

  const handleSave = async () => {
    setSaving(true);
    try {
      if (target === RISK_ALL) {
        const r = await postJson<{ count?: number }>('api/web/saveconfig/all', {
          clientId: '',
          capitalLimit: form.capital_limit,
          perStockLimit: 0,
          noOrderAfter: form.no_order_after,
          offlinePolicy: form.offline_policy,
          strategyParams: form.sp,
        });
        toast.success(`已批量应用到 ${r.count ?? 0} 个客户`);
      } else if (target === RISK_DEFAULT) {
        await postJson('api/web/defaultconfig', {
          capitalLimit: form.capital_limit,
          perStockLimit: 0,
          strategyParams: form.sp,
        });
        toast.success('已保存新客户默认风控模板');
      } else {
        const r = await postJson<{ config_version?: number }>('api/web/saveconfig', {
          clientId: target,
          running: form.running,
          capitalLimit: form.capital_limit,
          perStockLimit: 0,
          noOrderAfter: form.no_order_after,
          offlinePolicy: form.offline_policy,
          strategyParams: form.sp,
        });
        toast.success(`已保存并下发配置 v${r.config_version ?? '?'}`);
      }
      setOrigin(form);
      setDiffOpen(false);
      void qc.invalidateQueries({ queryKey: ['clients'] });
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '保存失败');
    } finally {
      setSaving(false);
    }
  };

  const toggleAuth = async () => {
    if (!curClient) return;
    await postJson('api/web/authorize', { clientId: curClient.client_id, authorized: !truthy(curClient.authorized) });
    toast.success(truthy(curClient.authorized) ? '已吊销授权' : '已授予交易授权');
    void refetchClients();
  };

  const toggleFreeze = async () => {
    if (!curClient || curClient.user_id == null) return;
    const freeze = curClient.account_status !== 'frozen';
    await postJson('api/web/freeze', { userId: curClient.user_id, frozen: freeze });
    toast.success(freeze ? '已冻结账户' : '已解冻账户');
    void refetchClients();
  };

  const isSingle = target !== RISK_ALL && target !== RISK_DEFAULT;

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">资金与风控参数中心</h2>
          <p className="text-xs text-[var(--ink-faint)]">5 大语义分组卡片 · 一键风险预设 · 保存前字段级 Diff 核对</p>
        </div>
        <div className="flex items-center gap-2 flex-wrap">
          <select className="term-select min-w-[240px]" value={target} onChange={(e) => setTarget(e.target.value)}>
            <option value={RISK_ALL}>★ 所有客户（批量应用）</option>
            <option value={RISK_DEFAULT}>新客户默认模板</option>
            {clients.map((c) => (
              <option key={c.client_id} value={c.client_id}>
                {c.name || c.account} ({c.account})
              </option>
            ))}
          </select>
          {isSingle && curClient && (
            <>
              <Button size="sm" variant={truthy(curClient.authorized) ? 'warn' : 'success'} onClick={() => void toggleAuth()}>
                {truthy(curClient.authorized) ? <ShieldOff className="w-3.5 h-3.5" /> : <ShieldCheck className="w-3.5 h-3.5" />}
                {truthy(curClient.authorized) ? '吊销授权' : '授予授权'}
              </Button>
              <Button size="sm" variant="ghost" onClick={() => void toggleFreeze()}>
                <Snowflake className="w-3.5 h-3.5" />
                {curClient.account_status === 'frozen' ? '解冻' : '冻结'}
              </Button>
            </>
          )}
          <Button size="sm" variant="accent" onClick={() => setDiffOpen(true)}>
            <Save className="w-3.5 h-3.5" /> 保存并预览 Diff {diffs.length > 0 && `(${diffs.length})`}
          </Button>
        </div>
      </div>

      {/* Presets Strip */}
      <div className="flex items-center gap-2 flex-wrap bg-[var(--surface)] border border-[var(--border)] rounded-[10px] px-3.5 py-2.5 text-xs">
        <span className="inline-flex items-center gap-1 font-semibold text-[var(--accent)]">
          <Sparkles className="w-3.5 h-3.5" /> 快速预设
        </span>
        {Object.entries(PRESETS).map(([k, p]) => (
          <button
            key={k}
            type="button"
            title={p.desc}
            onClick={() => {
              setForm((f) => ({ ...f, capital_limit: 0, sp: { ...f.sp, ...p.patch } }));
              toast.info(`已套用「${p.label}」预设（尚未保存）`);
            }}
            className="px-2.5 py-1 rounded-[6px] bg-[var(--surface-2)] hover:bg-[var(--accent-bg)] hover:text-[var(--accent)] border border-[var(--border)] font-medium cursor-pointer transition-colors"
          >
            {p.label}
          </button>
        ))}
        <span className="ml-auto text-[11px] text-[var(--ink-faint)]">
          {target === RISK_ALL ? '批量模式不改变各客户运行与授权状态' : target === RISK_DEFAULT ? '用于新建客户初始风控' : `编辑单客户：${curClient?.name || target}`}
        </span>
      </div>

      {/* 5 Grouped Parameter Cards */}
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
        {/* Card 1: Capital & Sizing */}
        <Card title="1. 仓位与资金上限" subtitle="占比% 与 绝对金额上限二选一">
          {isSingle && (
            <Field label="运行（开启自动交易）" hint="关闭后停止新开仓与策略自动执行">
              <Switch checked={form.running} onChange={(v) => setForm((f) => ({ ...f, running: v }))} />
            </Field>
          )}
          <Field label="程序用资最大占比 (%)" hint="与下方资金上限互斥">
            <input
              type="number"
              className="term-input font-num w-24 text-right"
              value={form.sp.program_use_ratio}
              onChange={(e) => {
                const v = Number(e.target.value) || 0;
                setForm((f) => ({ ...f, capital_limit: v > 0 ? 0 : f.capital_limit, sp: { ...f.sp, program_use_ratio: v } }));
              }}
            />
          </Field>
          <Field label="程序交易资金上限 (元)" hint="0 = 按上方占比">
            <input
              type="number"
              className="term-input font-num w-32 text-right"
              value={form.capital_limit}
              onChange={(e) => {
                const v = Number(e.target.value) || 0;
                setForm((f) => ({ ...f, capital_limit: v, sp: { ...f.sp, program_use_ratio: v > 0 ? 0 : f.sp.program_use_ratio } }));
              }}
            />
          </Field>
          <Field label="单股资金占比 (%)" hint="仓位封顶（0=关闭）">
            <input type="number" className="term-input font-num w-24 text-right" value={form.sp.per_stock_capital_ratio} onChange={(e) => setSp('per_stock_capital_ratio', Number(e.target.value) || 0)} />
          </Field>
          <Field label="单股风险占比 (%)" hint="止损亏损上限（并行）">
            <input type="number" className="term-input font-num w-24 text-right" value={form.sp.per_stock_risk_ratio} onChange={(e) => setSp('per_stock_risk_ratio', Number(e.target.value) || 0)} />
          </Field>
          <Field label="定仓计算基数">
            <select className="term-select w-32" value={form.sp.sizing_basis} onChange={(e) => setSp('sizing_basis', e.target.value as 'total' | 'available')}>
              <option value="total">总资产</option>
              <option value="available">可用资金</option>
            </select>
          </Field>
          <Field label="启用融资购买力" hint="信用账户两融额度">
            <Switch checked={form.sp.use_margin_financing} onChange={(v) => setSp('use_margin_financing', v)} />
          </Field>
          <Field label="预留现金 / 预留融资 (元)">
            <div className="flex items-center gap-1.5">
              <input type="number" className="term-input font-num w-24 text-right" value={form.sp.reserve_cash} onChange={(e) => setSp('reserve_cash', Number(e.target.value) || 0)} />
              <span className="text-faint">/</span>
              <input type="number" className="term-input font-num w-24 text-right" value={form.sp.reserve_financing} onChange={(e) => setSp('reserve_financing', Number(e.target.value) || 0)} />
            </div>
          </Field>
        </Card>

        {/* Card 2: TP / SL / ATR / Add */}
        <Card title="2. 止盈止损 · ATR 追踪与加仓">
          <Field label="启用固定止盈"><Switch checked={form.sp.enable_tp} onChange={(v) => setSp('enable_tp', v)} /></Field>
          <Field label="启用止损"><Switch checked={form.sp.enable_sl} onChange={(v) => setSp('enable_sl', v)} /></Field>
          <Field label="启用 ATR 移动止损"><Switch checked={form.sp.enable_atr_stop} onChange={(v) => setSp('enable_atr_stop', v)} /></Field>
          <Field label="ATR 倍数 / 减仓比例 (%)">
            <div className="flex items-center gap-1.5">
              <input type="number" step="0.1" className="term-input font-num w-20 text-right" value={form.sp.m_atr} onChange={(e) => setSp('m_atr', Number(e.target.value) || 0)} />
              <span className="text-faint">/</span>
              <input type="number" className="term-input font-num w-20 text-right" value={form.sp.trail_ratio} onChange={(e) => setSp('trail_ratio', Number(e.target.value) || 0)} />
            </div>
          </Field>
          <Field label="持仓中加仓（默认）" hint="可在股票池逐只覆盖">
            <Switch checked={form.sp.bos_add} onChange={(v) => setSp('bos_add', v)} />
          </Field>
          <Field label="最大加仓次数 / 方式">
            <div className="flex items-center gap-1.5">
              <input type="number" className="term-input font-num w-16 text-right" value={form.sp.bos_add_limit} onChange={(e) => setSp('bos_add_limit', Number(e.target.value) || 1)} />
              <select className="term-select w-28" value={form.sp.add_mode} onChange={(e) => setSp('add_mode', e.target.value as 'shrink' | 'equal' | 'grow')}>
                <option value="shrink">缩量 (½)</option>
                <option value="equal">等量 (1×)</option>
                <option value="grow">增量 (2×)</option>
              </select>
            </div>
          </Field>
          <Field label="流星线离场 / 上影倍数">
            <div className="flex items-center gap-2">
              <Switch checked={form.sp.shooting_star_enabled} onChange={(v) => setSp('shooting_star_enabled', v)} />
              <input type="number" step="0.1" className="term-input font-num w-16 text-right" value={form.sp.shooting_star_ratio} onChange={(e) => setSp('shooting_star_ratio', Number(e.target.value) || 1.5)} />
            </div>
          </Field>
          <Field label="自动做T触发 高抛% / 低吸%">
            <div className="flex items-center gap-1.5">
              <input type="number" step="0.5" className="term-input font-num w-16 text-right" value={form.sp.dayt_up_trig} onChange={(e) => setSp('dayt_up_trig', Number(e.target.value) || 3)} />
              <span className="text-faint">/</span>
              <input type="number" step="0.5" className="term-input font-num w-16 text-right" value={form.sp.dayt_dip_trig} onChange={(e) => setSp('dayt_dip_trig', Number(e.target.value) || 5)} />
            </div>
          </Field>
        </Card>

        {/* Card 3: Multi-timeframe Risk Gates */}
        <Card title="3. 多周期风控闸门">
          <Field label="大盘日图风控" hint="上证 D1 看涨才买入"><Switch checked={form.sp.gate_mkt_d1} onChange={(v) => setSp('gate_mkt_d1', v)} /></Field>
          <Field label="大盘 60m 信号风控" hint="上证 60m 可买入才买入"><Switch checked={form.sp.gate_mkt_buyable} onChange={(v) => setSp('gate_mkt_buyable', v)} /></Field>
          <Field label="个股日图风控" hint="个股 D1 看涨才买入"><Switch checked={form.sp.gate_stock_d1} onChange={(v) => setSp('gate_stock_d1', v)} /></Field>
          <Field label="60m 均线风控" hint="MA短 > MA长才买入">
            <div className="flex items-center gap-1.5">
              <Switch checked={form.sp.gate_ma} onChange={(v) => setSp('gate_ma', v)} />
              <input type="number" className="term-input font-num w-14 text-right" value={form.sp.ma_fast} onChange={(e) => setSp('ma_fast', Number(e.target.value) || 5)} />
              <span className="text-faint">/</span>
              <input type="number" className="term-input font-num w-14 text-right" value={form.sp.ma_slow} onChange={(e) => setSp('ma_slow', Number(e.target.value) || 60)} />
            </div>
          </Field>
          <Field label="均线止损" hint="MA短 < MA长则平仓"><Switch checked={form.sp.ma_stop} onChange={(v) => setSp('ma_stop', v)} /></Field>
          <Field label="日图均线风控" hint="默认 MA5 ≥ MA200">
            <div className="flex items-center gap-1.5">
              <Switch checked={form.sp.gate_daily_ma} onChange={(v) => setSp('gate_daily_ma', v)} />
              <input type="number" className="term-input font-num w-14 text-right" value={form.sp.daily_ma_fast} onChange={(e) => setSp('daily_ma_fast', Number(e.target.value) || 5)} />
              <span className="text-faint">/</span>
              <input type="number" className="term-input font-num w-16 text-right" value={form.sp.daily_ma_slow} onChange={(e) => setSp('daily_ma_slow', Number(e.target.value) || 200)} />
            </div>
          </Field>
          <Field label="15 分钟确认闸" hint="开仓需 15m 出现牛 BOS/CHoCH"><Switch checked={form.sp.m15_confirm_required} onChange={(v) => setSp('m15_confirm_required', v)} /></Field>
        </Card>

        {/* Card 4: SMC / ICT Signal Engine */}
        <Card title="4. SMC / ICT 信号引擎">
          <Field label="ICT 价格行为信号" hint="Order Block + MSS（独立于 SMC，ICT 优先）"><Switch checked={form.sp.ict_enabled} onChange={(v) => setSp('ict_enabled', v)} /></Field>
          <Field label="摆动信号入场" hint="空仓时摆动牛 CHoCH 视为买入"><Switch checked={form.sp.swing_entry} onChange={(v) => setSp('swing_entry', v)} /></Field>
          <Field label="摆动入场仅摆动止损"><Switch checked={form.sp.swing_only_stop} onChange={(v) => setSp('swing_only_stop', v)} /></Field>
          <Field label="摆动入场仅摆动离场"><Switch checked={form.sp.swing_only_exit} onChange={(v) => setSp('swing_only_exit', v)} /></Field>
          <Field label="5 日高位 FVG 分层建仓"><Switch checked={form.sp.five_day_high_tiered} onChange={(v) => setSp('five_day_high_tiered', v)} /></Field>
          <Field label="MA50 贴近容差 (%)">
            <input type="number" step="0.1" className="term-input font-num w-20 text-right" value={Number(((form.sp.ma50_near_pct ?? 0.01) * 100).toFixed(2))} onChange={(e) => setSp('ma50_near_pct', (Number(e.target.value) || 1) / 100)} />
          </Field>
          <Field label="结构离场确认"><Switch checked={form.sp.struct_exit_confirm} onChange={(v) => setSp('struct_exit_confirm', v)} /></Field>
          <Field label="自动打新 / 调试导出代码">
            <div className="flex items-center gap-2">
              <Switch checked={form.sp.auto_ipo} onChange={(v) => setSp('auto_ipo', v)} />
              <input className="term-input font-num w-28" placeholder="可选代码" value={form.sp.debug_dump_symbol} onChange={(e) => setSp('debug_dump_symbol', e.target.value)} />
            </div>
          </Field>
        </Card>

        {/* Card 5: Execution, Adaptive Chase & Compliance */}
        <Card title="5. 执行拆单 · 自适应追价与 2025-07-07 合规" className="lg:col-span-2">
          <div className="grid grid-cols-1 md:grid-cols-2 gap-x-8">
            <div>
              <Field label="收盘禁单时刻">
                <input className="term-input font-num w-24 text-right" value={form.no_order_after} onChange={(e) => setForm((f) => ({ ...f, no_order_after: e.target.value }))} />
              </Field>
              <Field label="失联策略">
                <select className="term-select w-40" value={form.offline_policy} onChange={(e) => setForm((f) => ({ ...f, offline_policy: e.target.value }))}>
                  <option value="keep_until_close">继续到收盘即停</option>
                  <option value="halt">失联即停</option>
                </select>
              </Field>
              <Field label="下单溢价上限 (%) / 分笔阈值 (元)">
                <div className="flex items-center gap-1.5">
                  <input type="number" step="0.1" className="term-input font-num w-16 text-right" value={form.sp.exec_premium_pct} onChange={(e) => setSp('exec_premium_pct', Number(e.target.value) || 2)} />
                  <span className="text-faint">/</span>
                  <input type="number" className="term-input font-num w-28 text-right" value={form.sp.slice_amount} onChange={(e) => setSp('slice_amount', Number(e.target.value) || 200000)} />
                </div>
              </Field>
              <Field label="自适应追单步长 (%) / 最大偏离 (%)">
                <div className="flex items-center gap-1.5">
                  <input type="number" step="0.05" className="term-input font-num w-16 text-right" value={form.sp.chase_step_pct ?? 0.2} onChange={(e) => setSp('chase_step_pct', Number(e.target.value) || 0.2)} />
                  <span className="text-faint">/</span>
                  <input type="number" step="0.2" className="term-input font-num w-16 text-right" value={form.sp.chase_premium_pct ?? 2.0} onChange={(e) => setSp('chase_premium_pct', Number(e.target.value) || 2)} />
                </div>
              </Field>
            </div>
            <div>
              <Field label="追单间隔 (秒) / 最大追单次数">
                <div className="flex items-center gap-1.5">
                  <input type="number" step="0.5" className="term-input font-num w-16 text-right" value={form.sp.chase_interval_sec ?? 3} onChange={(e) => setSp('chase_interval_sec', Number(e.target.value) || 3)} />
                  <span className="text-faint">/</span>
                  <input type="number" className="term-input font-num w-16 text-right" value={form.sp.chase_max_tries ?? 6} onChange={(e) => setSp('chase_max_tries', Number(e.target.value) || 6)} />
                </div>
              </Field>
              <Field label="每秒报单硬限 / 每日报撤硬限" hint="交易所线 300/s · 20,000/日">
                <div className="flex items-center gap-1.5">
                  <input type="number" className="term-input font-num w-16 text-right" value={form.sp.max_orders_per_sec} onChange={(e) => setSp('max_orders_per_sec', Number(e.target.value) || 150)} />
                  <span className="text-faint">/</span>
                  <input type="number" className="term-input font-num w-24 text-right" value={form.sp.daily_order_hard_limit ?? 18000} onChange={(e) => setSp('daily_order_hard_limit', Number(e.target.value) || 18000)} />
                </div>
              </Field>
              <Field label="最大撤单率 (0–1) / 重复冷却 (秒)">
                <div className="flex items-center gap-1.5">
                  <input type="number" step="0.05" max={1} min={0.1} className="term-input font-num w-16 text-right" value={form.sp.max_cancel_ratio ?? 0.8} onChange={(e) => setSp('max_cancel_ratio', Number(e.target.value) || 0.8)} />
                  <span className="text-faint">/</span>
                  <input type="number" step="0.5" className="term-input font-num w-16 text-right" value={form.sp.dup_order_cooldown_sec ?? 2} onChange={(e) => setSp('dup_order_cooldown_sec', Number(e.target.value) || 2)} />
                </div>
              </Field>
              <Field label="单笔下单金额硬限 (元，0=不限)">
                <input type="number" className="term-input font-num w-32 text-right" value={form.sp.max_single_order_amount ?? 0} onChange={(e) => setSp('max_single_order_amount', Number(e.target.value) || 0)} />
              </Field>
            </div>
          </div>
        </Card>
      </div>

      {/* Diff Confirm Modal */}
      <Modal
        open={diffOpen}
        onClose={() => setDiffOpen(false)}
        title={
          <span className="inline-flex items-center gap-2">
            <GitCompare className="w-4 h-4 text-[var(--accent)]" />
            保存前变更核对 (Diff)
          </span>
        }
        subtitle={`目标：${target === RISK_ALL ? '所有已注册客户（批量覆盖）' : target === RISK_DEFAULT ? '新客户默认模板' : curClient?.name || target}`}
        widthClass="max-w-[620px]"
        footer={
          <>
            <Button variant="ghost" onClick={() => setDiffOpen(false)}>取消</Button>
            <Button variant={target === RISK_ALL ? 'danger' : 'accent'} loading={saving} onClick={() => void handleSave()}>
              <Shield className="w-3.5 h-3.5" /> {target === RISK_ALL ? '确认批量下发' : '确认保存下发'}
            </Button>
          </>
        }
      >
        {diffs.length === 0 ? (
          <div className="text-xs text-[var(--ink-muted)] py-4">
            与当前加载值相比没有字段变化。{target === RISK_ALL ? '若仍点击「确认批量下发」，会将该配置同步覆盖至全部客户端。' : ''}
          </div>
        ) : (
          <div className="overflow-x-auto max-h-[52vh] border border-[var(--border)] rounded-lg">
            <table className="term-table">
              <thead>
                <tr>
                  <th>参数</th>
                  <th className="text-right">修改前</th>
                  <th className="text-right">修改后</th>
                </tr>
              </thead>
              <tbody>
                {diffs.map((d) => (
                  <tr key={d.key}>
                    <td className="font-medium">{d.label}</td>
                    <td className="text-right font-num text-[var(--ink-faint)] line-through">{d.before}</td>
                    <td className="text-right font-num font-bold text-[var(--accent)]">{d.after}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </Modal>
    </div>
  );
};
