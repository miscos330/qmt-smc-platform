import React, { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import {
  Wallet,
  Activity,
  TrendingUp,
  Cpu,
  ShieldAlert,
  Ban,
  RotateCcw,
  Sparkles,
  CheckCircle2,
  AlertTriangle,
  Radio,
} from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import {
  acctStatusCn,
  clientStatusCn,
  cn,
  fmtClock,
  fmtMoney,
  fmtNum,
  fmtPct,
  fmtSigned,
  noteCn,
  orderStatusCn,
  originCn,
  pnlClass,
  truthy,
} from '@/lib/format';
import type {
  ClientRow,
  ComplianceFleet,
  EquityPoint,
  GlobalSummary,
  OrderRow,
  PositionsDetailResponse,
} from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Badge, Button, Card, ConfirmDialog, EmptyState, KpiCard, SymbolLink } from '@/components/ui/Primitives';

const ProgressMeter: React.FC<{ label: string; value: number; warn: number; max: number; unit?: string; sub?: string }> = ({
  label,
  value,
  warn,
  max,
  unit = '',
  sub,
}) => {
  const pct = max > 0 ? Math.min(100, (value / max) * 100) : 0;
  const tone = value >= max ? 'bg-[var(--up)]' : value >= warn ? 'bg-[var(--warn)]' : 'bg-[var(--down)]';
  return (
    <div className="min-w-0">
      <div className="flex items-baseline justify-between text-[11px] gap-2 mb-1">
        <span className="text-[var(--ink-muted)] truncate">{label}</span>
        <span className="font-num font-semibold text-[var(--ink)] shrink-0">
          {value.toLocaleString()}
          {unit} <span className="text-[var(--ink-faint)] font-normal">/ {max.toLocaleString()}{unit}</span>
        </span>
      </div>
      <div className="h-1.5 w-full rounded-full bg-[var(--bg)] border border-[var(--border)] overflow-hidden">
        <div className={cn('h-full rounded-full transition-all duration-300', tone)} style={{ width: `${pct}%` }} />
      </div>
      {sub && <div className="text-[10.5px] text-[var(--ink-faint)] font-num mt-0.5">{sub}</div>}
    </div>
  );
};

export const HomePage: React.FC = () => {
  const { unitCompact, signalrState, openRiskModal, liveEvents } = useUiStore();
  const [clientId, setClientId] = useState('');
  const [confirmAnalyze, setConfirmAnalyze] = useState(false);
  const [analyzing, setAnalyzing] = useState(false);

  const poll = signalrState === 'connected' ? 30_000 : 5_000;

  const { data: summary } = useQuery({
    queryKey: ['summary'],
    queryFn: () => getJson<GlobalSummary>('api/web/summary'),
    refetchInterval: poll,
  });

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
    refetchInterval: poll,
  });

  const q = clientId ? `?clientId=${encodeURIComponent(clientId)}` : '';
  const { data: posData } = useQuery({
    queryKey: ['positions', clientId],
    queryFn: () => getJson<PositionsDetailResponse>(`api/web/report/positions${q}`),
    refetchInterval: poll,
  });

  const { data: todayOrders = [] } = useQuery({
    queryKey: ['orders-today', clientId],
    queryFn: () => getJson<OrderRow[]>(`api/web/orders/today${q}`),
    refetchInterval: poll,
  });

  const { data: compResp } = useQuery({
    queryKey: ['compliance'],
    queryFn: () => getJson<{ ok: boolean; data: ComplianceFleet }>('api/web/risk/compliance'),
    refetchInterval: poll,
  });

  const { data: eqRaw = [] } = useQuery({
    queryKey: ['equity', 'global-spark'],
    queryFn: () => getJson<EquityPoint[]>('api/web/report/global'),
    staleTime: 120_000,
  });

  const sparkNav = useMemo(() => {
    const arr = (eqRaw || []).map((x) => Number(x.total_asset)).filter((v) => v > 0);
    return arr.slice(-30);
  }, [eqRaw]);

  const maxVer = useMemo(
    () => clients.reduce((m, c) => (c.client_version && c.client_version > m ? c.client_version : m), ''),
    [clients],
  );

  const dayRate = useMemo(() => {
    const tot = Number(summary?.total_asset ?? 0);
    const d = Number(summary?.pnl_day ?? 0);
    const base = tot - d;
    return base > 0 ? d / base : null;
  }, [summary]);

  const totalRate = useMemo(() => {
    const tot = Number(summary?.total_asset ?? 0);
    const p = Number(summary?.pnl_total ?? 0);
    const base = tot - p;
    return base > 0 ? p / base : null;
  }, [summary]);

  const comp = compResp?.data;

  const runAnalyze = async () => {
    setAnalyzing(true);
    try {
      const r = await postJson<{ ok: boolean; msg?: string }>('api/web/positions/analyze');
      if (r.ok) toast.success(r.msg || '已触发持仓分析任务');
      else toast.error(r.msg || '触发失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '分析请求失败');
    } finally {
      setAnalyzing(false);
      setConfirmAnalyze(false);
    }
  };

  return (
    <div className="space-y-4">
      {/* Top Toolbar */}
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">交易总控台</h2>
          <p className="text-xs text-[var(--ink-faint)]">全局实时净值、客户端心跳健康、程序化合规配额与当日成交</p>
        </div>
        <div className="flex items-center gap-2">
          <span className="text-xs text-[var(--ink-muted)]">下钻账户</span>
          <select
            className="term-select min-w-[210px]"
            value={clientId}
            onChange={(e) => setClientId(e.target.value)}
          >
            <option value="">全部账户（全局聚合）</option>
            {clients.map((c) => (
              <option key={c.client_id} value={c.client_id}>
                {c.name || c.account} ({c.account})
              </option>
            ))}
          </select>
        </div>
      </div>

      {/* 4 Bento KPI Cards */}
      <div className="grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-4 gap-3">
        <KpiCard
          label="全局总资产"
          value={fmtMoney(summary?.total_asset, unitCompact)}
          sub={`活跃持仓 ${(posData?.positions || []).length} 条`}
          icon={<Wallet className="w-4 h-4" />}
          spark={sparkNav}
          sparkColor="var(--info-hex)"
        />
        <KpiCard
          label="当日盈亏（汇总）"
          value={fmtSigned(summary?.pnl_day, unitCompact)}
          sub={dayRate === null ? '—' : `较昨收 ${fmtPct(dayRate, true)}`}
          valueClassName={pnlClass(summary?.pnl_day)}
          icon={<Activity className="w-4 h-4" />}
        />
        <KpiCard
          label="累计盈亏（汇总）"
          value={fmtSigned(summary?.pnl_total, unitCompact)}
          sub={totalRate === null ? '—' : `累计回报 ${fmtPct(totalRate, true)}`}
          valueClassName={pnlClass(summary?.pnl_total)}
          icon={<TrendingUp className="w-4 h-4" />}
        />
        <KpiCard
          label="在线 / 总客户端"
          value={
            <span>
              <span className={summary?.online_clients ? 'text-down' : 'text-muted'}>{summary?.online_clients ?? 0}</span>
              <span className="text-[var(--ink-faint)] text-base font-normal"> / {summary?.total_clients ?? 0}</span>
            </span>
          }
          sub={`运行中 ${clients.filter((c) => truthy(c.running)).length} · 已授权 ${clients.filter((c) => truthy(c.authorized)).length}`}
          icon={<Cpu className="w-4 h-4" />}
        />
      </div>

      {/* CSRC 2025-07-07 Compliance Bar */}
      <Card
        title={
          <>
            <span>程序化交易合规监控</span>
            <Badge tone="neutral">2025-07-07 细则</Badge>
            {comp?.global_kill_switched ? (
              <Badge tone="up">已急停 KILL-SWITCH</Badge>
            ) : comp?.status === 'critical' ? (
              <Badge tone="up">警戒超限</Badge>
            ) : comp?.status === 'warn' ? (
              <Badge tone="warn">接近阈值</Badge>
            ) : (
              <Badge tone="down">合规正常</Badge>
            )}
          </>
        }
        subtitle="同一实际控制人全端穿透聚合（交易所高频红线：300 笔/秒、20,000 笔/日）"
        actions={
          <>
            <Button size="xs" variant="warn" onClick={() => openRiskModal('cancel', clientId)}>
              <Ban className="w-3.5 h-3.5" /> 全撤挂单
            </Button>
            <Button size="xs" variant="danger" onClick={() => openRiskModal('kill', clientId)}>
              <ShieldAlert className="w-3.5 h-3.5" /> 紧急急停
            </Button>
            <Button size="xs" variant="success" onClick={() => openRiskModal('resume', clientId)}>
              <RotateCcw className="w-3.5 h-3.5" /> 解除急停
            </Button>
          </>
        }
      >
        <div className="grid grid-cols-1 md:grid-cols-3 gap-5">
          <ProgressMeter
            label="今日报撤总事件"
            value={comp?.aggregate.total_events_today ?? 0}
            warn={comp?.limits.daily_warn ?? 12000}
            max={comp?.limits.daily_hard ?? 18000}
            sub={`申报 ${comp?.aggregate.orders_today ?? 0} · 撤单 ${comp?.aggregate.cancels_today ?? 0} · 拦截 ${comp?.aggregate.blocked_today ?? 0}`}
          />
          <ProgressMeter
            label="聚合峰值速率"
            value={comp?.aggregate.sum_peak_per_sec ?? 0}
            warn={comp?.limits.per_second_warn ?? 50}
            max={comp?.limits.per_second_hard ?? 150}
            unit=" 笔/s"
            sub="本地硬限 150 笔/秒 · 交易所高频线 300 笔/秒"
          />
          <ProgressMeter
            label="全端撤单率"
            value={Number((((comp?.aggregate.cancel_ratio ?? 0) * 100)).toFixed(1))}
            warn={(comp?.limits.cancel_ratio_warn ?? 0.6) * 100}
            max={(comp?.limits.cancel_ratio_hard ?? 0.8) * 100}
            unit="%"
            sub="超过 80% 自动暂停追单撤挂"
          />
        </div>
      </Card>

      {/* Dual Column: Client Fleet Health Matrix + Live Event Feed */}
      <div className="grid grid-cols-1 xl:grid-cols-12 gap-4">
        <Card title={`客户端连接矩阵 (${clients.length})`} noPad className="xl:col-span-9">
          <div className="overflow-x-auto">
            <table className="term-table">
              <thead>
                <tr>
                  <th>状态</th>
                  <th>名称 / ID</th>
                  <th>账号</th>
                  <th>版本</th>
                  <th className="text-right">延迟</th>
                  <th>授权 / 运行</th>
                  <th className="text-right">总资产</th>
                  <th className="text-right">可用</th>
                  <th className="text-right">当日盈亏</th>
                  <th className="text-right">持仓</th>
                </tr>
              </thead>
              <tbody>
                {clients.map((c) => {
                  const v = c.client_version || '';
                  const isOld = Boolean(v && maxVer && v < maxVer);
                  const isOn = c.status === 'online';
                  const lat = isOn && c.latency_ms != null ? `${Math.round(c.latency_ms)}ms` : '—';
                  return (
                    <tr
                      key={c.client_id}
                      onClick={() => setClientId(clientId === c.client_id ? '' : c.client_id)}
                      className={cn('cursor-pointer', clientId === c.client_id && 'bg-[var(--accent-bg)]!')}
                    >
                      <td>
                        <Badge tone={isOn ? 'down' : c.status === 'disabled' ? 'warn' : 'neutral'}>
                          <span
                            className={cn(
                              'w-1.5 h-1.5 rounded-full',
                              isOn ? 'bg-[var(--down)]' : c.status === 'disabled' ? 'bg-[var(--warn)]' : 'bg-[var(--ink-faint)]',
                            )}
                          />
                          {clientStatusCn(c.status)}
                        </Badge>
                      </td>
                      <td>
                        <div className="font-semibold text-[var(--ink)]">{c.name || '未命名'}</div>
                        <div className="font-num text-[11px] text-[var(--ink-faint)]">{c.client_id}</div>
                      </td>
                      <td>
                        <div className="font-num">{c.account}</div>
                        <div className="text-[11px] text-[var(--ink-faint)]">{acctStatusCn(c.account_status)}</div>
                      </td>
                      <td className="font-num text-xs">
                        <span className="inline-flex items-center gap-1">
                          {v || '—'}
                          {isOld ? (
                            <AlertTriangle className="w-3.5 h-3.5 text-[var(--warn)]" aria-label="旧版本" />
                          ) : v ? (
                            <CheckCircle2 className="w-3.5 h-3.5 text-[var(--down)]" aria-label="最新" />
                          ) : null}
                        </span>
                      </td>
                      <td className="text-right font-num text-xs text-[var(--ink-muted)]">{lat}</td>
                      <td>
                        <div className="flex items-center gap-1">
                          <Badge tone={truthy(c.authorized) ? 'info' : 'neutral'}>
                            {truthy(c.authorized) ? '已授' : '未授'}
                          </Badge>
                          <Badge tone={truthy(c.running) ? 'up' : 'neutral'}>
                            {truthy(c.running) ? '运行' : '停'}
                          </Badge>
                        </div>
                      </td>
                      <td className="text-right font-num">{fmtMoney(c.total_asset, unitCompact)}</td>
                      <td className="text-right font-num text-[var(--ink-muted)]">{fmtMoney(c.available, unitCompact)}</td>
                      <td className={cn('text-right font-num font-semibold', pnlClass(c.pnl_day))}>
                        {fmtSigned(c.pnl_day, unitCompact)}
                      </td>
                      <td className="text-right font-num">{c.pos_count ?? 0}</td>
                    </tr>
                  );
                })}
                {clients.length === 0 && (
                  <tr>
                    <td colSpan={10}>
                      <EmptyState text="暂无客户端接入" sub="等待 QMT 客户端使用 access_key 与 HMAC 注册" />
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        </Card>

        <Card
          title={
            <>
              <Radio className="w-3.5 h-3.5 text-[var(--accent)]" />
              <span>实时事件流</span>
            </>
          }
          noPad
          className="xl:col-span-3 flex flex-col max-h-[380px]"
          bodyClassName="flex-1 overflow-y-auto divide-y divide-[var(--border)]/60"
        >
          {liveEvents.length === 0 ? (
            <EmptyState text="静默监听中" sub="成交、急停、上下线与回测事件将实时推送至此" />
          ) : (
            liveEvents.map((ev) => (
              <div key={ev.id} className="px-3.5 py-2 text-xs">
                <div className="flex items-center justify-between gap-2">
                  <Badge tone={ev.topic === 'compliance' ? 'up' : ev.topic === 'orders' ? 'accent' : 'info'}>
                    {ev.topic}
                  </Badge>
                  <span className="font-num text-[10.5px] text-[var(--ink-faint)]">{fmtClock(ev.ts)}</span>
                </div>
                <div className="text-[var(--ink)] mt-1 leading-snug">{ev.summary}</div>
              </div>
            ))
          )}
        </Card>
      </div>

      {/* Account Summary */}
      <Card title="账户汇总（按账户 + 总汇总）" noPad>
        <div className="overflow-x-auto">
          <table className="term-table">
            <thead>
              <tr>
                <th>客户</th>
                <th className="text-right">持仓市值</th>
                <th className="text-right">账户净值</th>
                <th className="text-right">累计盈亏</th>
                <th className="text-right">当日盈亏</th>
                <th className="text-right">持仓浮盈</th>
              </tr>
            </thead>
            <tbody>
              {(posData?.accounts || []).map((a, i) => (
                <tr key={a.client_id || i}>
                  <td className="font-medium">{a.client_name || a.client_id}</td>
                  <td className="text-right font-num">{fmtMoney(a.market_value, unitCompact)}</td>
                  <td className="text-right font-num">{fmtMoney(a.net_value, unitCompact)}</td>
                  <td className={cn('text-right font-num', pnlClass(a.pnl_total))}>{fmtSigned(a.pnl_total, unitCompact)}</td>
                  <td className={cn('text-right font-num', pnlClass(a.pnl_day))}>{fmtSigned(a.pnl_day, unitCompact)}</td>
                  <td className={cn('text-right font-num', pnlClass(a.pos_pnl))}>{fmtSigned(a.pos_pnl, unitCompact)}</td>
                </tr>
              ))}
              {(posData?.accounts || []).length > 0 && posData?.total && (
                <tr className="totrow">
                  <td>总汇总</td>
                  <td className="text-right font-num">{fmtMoney(posData.total.market_value, unitCompact)}</td>
                  <td className="text-right font-num">{fmtMoney(posData.total.net_value, unitCompact)}</td>
                  <td className={cn('text-right font-num', pnlClass(posData.total.pnl_total))}>
                    {fmtSigned(posData.total.pnl_total, unitCompact)}
                  </td>
                  <td className={cn('text-right font-num', pnlClass(posData.total.pnl_day))}>
                    {fmtSigned(posData.total.pnl_day, unitCompact)}
                  </td>
                  <td className={cn('text-right font-num', pnlClass(posData.total.pos_pnl))}>
                    {fmtSigned(posData.total.pos_pnl, unitCompact)}
                  </td>
                </tr>
              )}
              {!(posData?.accounts?.length) && (
                <tr>
                  <td colSpan={6}>
                    <EmptyState text="暂无账户净值数据" />
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </Card>

      {/* Current Positions */}
      <Card
        title={`当前持仓明细 (${posData?.positions?.length ?? 0})`}
        subtitle="点击任意代码直接打开右侧 SMC/ICT 交互式 K 线抽屉"
        actions={
          <Button size="xs" variant="primary" onClick={() => setConfirmAnalyze(true)}>
            <Sparkles className="w-3.5 h-3.5" /> AI 分析持仓
          </Button>
        }
        noPad
      >
        <div className="overflow-x-auto">
          <table className="term-table">
            <thead>
              <tr>
                <th>客户</th>
                <th>标的</th>
                <th className="text-right">数量</th>
                <th className="text-right">可用</th>
                <th className="text-right">成本</th>
                <th className="text-right">现价</th>
                <th className="text-right">市值</th>
                <th className="text-right">浮盈</th>
                <th className="text-right">当日盈亏</th>
                <th className="text-right">盈亏%</th>
              </tr>
            </thead>
            <tbody>
              {(posData?.positions || []).map((p, i) => {
                const dbase =
                  p.market_value != null && p.day_pnl != null && p.market_value - p.day_pnl > 0
                    ? p.day_pnl / (p.market_value - p.day_pnl)
                    : null;
                return (
                  <tr key={`${p.client_id || i}-${p.symbol}`}>
                    <td className="text-[var(--ink-muted)]">{p.client_name || ''}</td>
                    <td>
                      <SymbolLink symbol={p.symbol} name={p.name} clientId={p.client_id || clientId || undefined} />
                    </td>
                    <td className="text-right font-num">{p.volume}</td>
                    <td className="text-right font-num text-[var(--ink-muted)]">{p.can_use_volume}</td>
                    <td className="text-right font-num">{fmtNum(p.avg_cost)}</td>
                    <td className="text-right font-num font-semibold">{fmtNum(p.price)}</td>
                    <td className="text-right font-num">{fmtMoney(p.market_value, unitCompact)}</td>
                    <td className={cn('text-right font-num font-semibold', pnlClass(p.pnl))}>
                      {fmtSigned(p.pnl, unitCompact)}
                    </td>
                    <td className={cn('text-right font-num', pnlClass(p.day_pnl))}>
                      {p.day_pnl == null ? '—' : `${fmtSigned(p.day_pnl, unitCompact)}${dbase == null ? '' : ` (${fmtPct(dbase, true)})`}`}
                    </td>
                    <td className={cn('text-right font-num font-semibold', pnlClass(p.pnl_pct))}>
                      {fmtPct(p.pnl_pct, true)}
                    </td>
                  </tr>
                );
              })}
              {!(posData?.positions?.length) && (
                <tr>
                  <td colSpan={10}>
                    <EmptyState text="当前无持仓" />
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </Card>

      {/* Today's Orders */}
      <Card title={`今日交易记录 (${todayOrders.length})`} noPad>
        <div className="overflow-x-auto">
          <table className="term-table">
            <thead>
              <tr>
                <th>时间</th>
                <th>客户</th>
                <th>标的</th>
                <th>方向</th>
                <th>来源</th>
                <th className="text-right">价格</th>
                <th className="text-right">数量</th>
                <th>状态</th>
                <th>策略动机</th>
              </tr>
            </thead>
            <tbody>
              {todayOrders.map((o, i) => {
                const st = orderStatusCn(o.status);
                return (
                  <tr key={o.id || i}>
                    <td className="font-num text-xs text-[var(--ink-muted)]">{fmtClock(o.order_time)}</td>
                    <td>{o.client_name || ''}</td>
                    <td>
                      <SymbolLink symbol={o.symbol} name={o.stock_name || o.name} clientId={o.client_id} />
                    </td>
                    <td>
                      <Badge tone={o.side === 'buy' ? 'up' : 'down'}>{o.side === 'buy' ? '买入' : '卖出'}</Badge>
                    </td>
                    <td className="text-xs text-[var(--ink-muted)]">{originCn(o.origin)}</td>
                    <td className="text-right font-num">{fmtNum(o.price)}</td>
                    <td className="text-right font-num">{o.volume ?? 0}</td>
                    <td>
                      <Badge tone={st.tone === 'muted' ? 'neutral' : st.tone}>{st.label}</Badge>
                    </td>
                    <td className="text-xs text-[var(--ink-muted)]">{noteCn(o.note)}</td>
                  </tr>
                );
              })}
              {todayOrders.length === 0 && (
                <tr>
                  <td colSpan={9}>
                    <EmptyState text="今日暂无成交或委托" />
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </Card>

      <ConfirmDialog
        open={confirmAnalyze}
        onClose={() => setConfirmAnalyze(false)}
        onConfirm={runAnalyze}
        loading={analyzing}
        tone="primary"
        title="触发 AI 持仓分析"
        description="将导出当前持仓快照并触发本机分析任务（需服务端 appsettings.json 显式开启 EnableCliRunner）。是否继续？"
        confirmLabel="触发分析"
      />
    </div>
  );
};
