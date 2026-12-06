import React, { useMemo, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useVirtualizer } from '@tanstack/react-virtual';
import { toast } from 'sonner';
import { ArrowLeft, CandlestickChart, Download, RefreshCw, Trash2 } from 'lucide-react';
import type * as echarts from 'echarts';
import { getJson, postJson } from '@/lib/http';
import { boardOf, cn, exportCsv, fmtNum, fmtPct, fmtSigTime, pnlClass, sigSortKey } from '@/lib/format';
import {
  analyzeSignals,
  BLOCK_REASON_META,
  DEFAULT_SIGNAL_GATES,
  isMarketRow,
  sideCn,
  sigCategory,
  type BlockReasonKey,
  type SignalGates,
} from '@/lib/signals';
import type { ClientRow, PositionsDetailResponse, SignalRow, StrategyParams } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Badge, Button, Card, ConfirmDialog, EmptyState, KpiCard, ReasonChip, Segmented, Switch, SymbolLink } from '@/components/ui/Primitives';
import { EChartBox, chartColors } from '@/components/ui/EChartBox';

export const SignalsPage: React.FC = () => {
  const { theme, openChart, signalrState } = useUiStore();
  const [clientId, setClientId] = useState('');
  const [search, setSearch] = useState('');
  const [limit, setLimit] = useState(2000);
  const [pnlMode, setPnlMode] = useState<'real' | 'signal'>('real');
  const [detailSym, setDetailSym] = useState<string | null>(null);
  const [reasonFilter, setReasonFilter] = useState<'all' | 'active' | BlockReasonKey>('all');
  const [autoRefresh, setAutoRefresh] = useState(false);
  const [clearRange, setClearRange] = useState('1m');
  const [clearOpen, setClearOpen] = useState(false);
  const [followConfirm, setFollowConfirm] = useState(false);

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
  });

  const { data: rawSignals = [], isFetching, refetch } = useQuery({
    queryKey: ['signals', clientId, limit],
    queryFn: async () => {
      const p = new URLSearchParams({ limit: String(limit) });
      if (clientId) p.set('clientId', clientId);
      const arr = await getJson<SignalRow[]>(`api/web/signals?${p.toString()}`);
      return (arr || []).slice().sort((a, b) => sigSortKey(b.bar_time) - sigSortKey(a.bar_time));
    },
    refetchInterval: autoRefresh ? (signalrState === 'connected' ? 15_000 : 5_000) : false,
  });

  const { data: posData } = useQuery({
    queryKey: ['positions', clientId],
    queryFn: () => getJson<PositionsDetailResponse>(`api/web/report/positions${clientId ? `?clientId=${encodeURIComponent(clientId)}` : ''}`),
  });

  const inferredClientId = useMemo(() => {
    if (clientId) return clientId;
    const ids = Array.from(new Set(rawSignals.filter((r) => !isMarketRow(r)).map((r) => r.client_id).filter(Boolean)));
    return ids.length === 1 ? ids[0]! : '';
  }, [clientId, rawSignals]);

  const { data: cfgData } = useQuery({
    queryKey: ['client-config-gates', inferredClientId],
    queryFn: () => getJson<{ ok: boolean; strategy_params?: Partial<StrategyParams> }>(`api/web/clientconfig?clientId=${encodeURIComponent(inferredClientId)}`),
    enabled: Boolean(inferredClientId),
  });

  const { data: followData, refetch: refetchFollow } = useQuery({
    queryKey: ['follow-status'],
    queryFn: () => getJson<{ enabled: boolean; source?: string | null }>('api/web/follow/status'),
  });

  const gates = useMemo<SignalGates>(() => {
    const sp = cfgData?.strategy_params;
    if (!sp) return DEFAULT_SIGNAL_GATES;
    return {
      stock_d1: sp.gate_stock_d1 === true,
      mkt_d1: sp.gate_mkt_d1 !== false,
      mkt_buyable: sp.gate_mkt_buyable !== false,
      ma: sp.gate_ma !== false,
      posSize: Number(sp.per_stock_capital_ratio) || 5,
      useRatio: Number(sp.program_use_ratio) || 100,
      addOn: sp.bos_add === true,
    };
  }, [cfgData]);

  const livePriceBySym = useMemo(() => {
    const m: Record<string, number> = {};
    for (const p of posData?.positions || []) {
      if (p.symbol && p.price != null) m[p.symbol] = Number(p.price);
    }
    return m;
  }, [posData]);

  const analyzed = useMemo(
    () => analyzeSignals(rawSignals, gates, pnlMode === 'real', livePriceBySym),
    [rawSignals, gates, pnlMode, livePriceBySym],
  );

  // Scoped rows for table (either aggregate by symbol or detail timeline for one symbol)
  const scopedRows = useMemo(() => {
    const nonMkt = rawSignals.filter((r) => !isMarketRow(r));
    if (detailSym) {
      return nonMkt.filter((r) => {
        if (r.symbol !== detailSym) return false;
        const br = analyzed.reasonMap.get(r);
        if (reasonFilter === 'active') return !br;
        if (reasonFilter !== 'all') return br === reasonFilter;
        return true;
      });
    }
    const q = search.trim().toLowerCase();
    const filtered = q
      ? nonMkt.filter(
          (r) =>
            (r.symbol || '').toLowerCase().includes(q) ||
            (r.name || '').toLowerCase().includes(q),
        )
      : nonMkt;

    const latestBySym = new Map<string, { row: SignalRow; count: number; blocked: number }>();
    for (const r of filtered) {
      const cur = latestBySym.get(r.symbol);
      const isBlk = analyzed.reasonMap.has(r) ? 1 : 0;
      if (!cur) latestBySym.set(r.symbol, { row: r, count: 1, blocked: isBlk });
      else {
        cur.count++;
        cur.blocked += isBlk;
      }
    }
    return Array.from(latestBySym.values());
  }, [rawSignals, detailSym, search, reasonFilter, analyzed.reasonMap]);

  // Virtualizer for detail / aggregate list (smooth 60fps for 2,000+ rows)
  const parentRef = useRef<HTMLDivElement | null>(null);
  const rowVirtualizer = useVirtualizer({
    count: scopedRows.length,
    getScrollElement: () => parentRef.current,
    estimateSize: () => 36,
    overscan: 14,
  });

  // Funnel Chart Option
  const funnelOption = useMemo<echarts.EChartsOption>(() => {
    const cc = chartColors(theme);
    const steps = analyzed.stats.funnel;
    return {
      tooltip: {
        trigger: 'axis',
        axisPointer: { type: 'shadow' },
        backgroundColor: cc.tooltipBg,
        borderColor: cc.tooltipBorder,
        textStyle: { color: cc.tooltipText, fontSize: 12 },
        formatter: (ps: unknown) => {
          const item = (ps as Array<{ dataIndex: number }>)[0];
          const st = steps[item.dataIndex];
          if (!st) return '';
          return `<b>${st.name}</b><br/>剩余：${st.count} 笔${st.dropped ? `<br/>本闸拦截：-${st.dropped} 笔` : ''}`;
        },
      },
      grid: { left: 96, right: 36, top: 10, bottom: 20 },
      xAxis: { type: 'value', axisLabel: { color: cc.text, fontSize: 10.5 }, splitLine: { lineStyle: { color: cc.grid } } },
      yAxis: {
        type: 'category',
        inverse: true,
        data: steps.map((s) => s.name),
        axisLabel: { color: cc.text, fontSize: 11 },
        axisLine: { lineStyle: { color: cc.axis } },
      },
      series: [
        {
          type: 'bar',
          barMaxWidth: 18,
          data: steps.map((s, i) => ({
            value: s.count,
            itemStyle: {
              borderRadius: [0, 4, 4, 0],
              color: i === 0 ? cc.info : i === steps.length - 1 ? cc.up : cc.accent,
            },
          })),
          label: { show: true, position: 'right', color: cc.text, fontSize: 10.5, fontFamily: 'JetBrains Mono' },
        },
      ],
    };
  }, [analyzed.stats.funnel, theme]);

  // Dual Cumulative Return Curve (拟真 vs 纯信号)
  const curveOption = useMemo<echarts.EChartsOption>(() => {
    const cc = chartColors(theme);
    const pts = analyzed.curves;
    return {
      tooltip: {
        trigger: 'axis',
        backgroundColor: cc.tooltipBg,
        borderColor: cc.tooltipBorder,
        textStyle: { color: cc.tooltipText, fontSize: 12 },
      },
      legend: {
        top: 0,
        right: 8,
        textStyle: { color: cc.text, fontSize: 11 },
        data: ['拟真收益(含仓位约束)', '信号收益水平(无仓位上限)'],
      },
      grid: { left: 52, right: 16, top: 28, bottom: 24 },
      xAxis: {
        type: 'category',
        data: pts.map((p) => fmtSigTime(p.barTime).slice(5, 10)),
        axisLabel: { color: cc.text, fontSize: 10 },
        axisLine: { lineStyle: { color: cc.axis } },
      },
      yAxis: {
        type: 'value',
        axisLabel: { color: cc.text, fontSize: 10, formatter: '{value}%' },
        splitLine: { lineStyle: { color: cc.grid } },
      },
      series: [
        {
          name: '拟真收益(含仓位约束)',
          type: 'line',
          showSymbol: false,
          smooth: true,
          lineStyle: { color: cc.up, width: 2 },
          data: pts.map((p) => p.realCumPct),
        },
        {
          name: '信号收益水平(无仓位上限)',
          type: 'line',
          showSymbol: false,
          smooth: true,
          lineStyle: { color: cc.info, width: 1.5, type: 'dashed' },
          data: pts.map((p) => p.signalCumPct),
        },
      ],
    };
  }, [analyzed.curves, theme]);

  const clientName = (cid?: string) => {
    if (!cid) return '';
    const c = clients.find((x) => x.client_id === cid);
    return c ? c.name || c.account : cid;
  };

  const toggleFollow = async (next: boolean) => {
    if (next) {
      setFollowConfirm(true);
      return;
    }
    await postJson('api/web/follow/toggle', { enabled: false });
    toast.success('已关闭跟单模式');
    void refetchFollow();
  };

  const st = analyzed.stats;
  const passRate = st.totalBuyCandidates > 0 ? st.executableBuys / st.totalBuyCandidates : null;

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">SMC / ICT 信号漏斗与诊断</h2>
          <p className="text-xs text-[var(--ink-faint)]">
            实时追踪 SMC / ICT 策略信号、8 类多周期买闸拦截漏斗与拟真 / 纯信号双收益对比（A 股红涨绿跌）
          </p>
        </div>
        <div className="flex items-center gap-2 flex-wrap">
          <Switch
            checked={Boolean(followData?.enabled)}
            onChange={(v) => void toggleFollow(v)}
            label={
              <span className="text-xs text-[var(--ink-muted)]">
                跟单模式{followData?.source ? ` (源: ${clientName(followData.source)})` : ''}
              </span>
            }
          />
          <Button
            size="xs"
            variant="ghost"
            onClick={() =>
              exportCsv(
                `signals_${detailSym || 'all'}_${new Date().toISOString().slice(0, 10)}.csv`,
                ['时间', '客户', '代码', '名称', '类别', '方向', '价格', '止损', '止盈', '拦截原因'],
                rawSignals
                  .filter((r) => !isMarketRow(r) && (!detailSym || r.symbol === detailSym))
                  .map((r) => [
                    fmtSigTime(r.bar_time),
                    clientName(r.client_id),
                    r.symbol,
                    r.name || '',
                    sigCategory(r),
                    sideCn(r.side),
                    r.entry ?? '',
                    r.sl ?? '',
                    r.tp ?? '',
                    analyzed.reasonMap.get(r) ? BLOCK_REASON_META[analyzed.reasonMap.get(r)!].label : '',
                  ]),
              )
            }
          >
            <Download className="w-3.5 h-3.5" /> 导出
          </Button>
          <select className="term-select text-xs !h-7 !py-0 !leading-[26px]" value={clearRange} onChange={(e) => setClearRange(e.target.value)}>
            <option value="1m">1月前</option>
            <option value="6m">6月前</option>
            <option value="1y">1年前</option>
            <option value="all">全部</option>
          </select>
          <Button size="xs" variant="danger" onClick={() => setClearOpen(true)}>
            <Trash2 className="w-3.5 h-3.5" /> 清除
          </Button>
        </div>
      </div>

      {/* KPI Row */}
      <div className="grid grid-cols-2 lg:grid-cols-5 gap-3">
        <KpiCard
          label={`理论累计 (${pnlMode === 'real' ? '拟真' : '纯信号'})`}
          value={fmtPct(st.sumRet, true)}
          sub={st.floatN > 0 ? `含 ${st.floatN} 笔浮动 ${fmtPct(st.floatRet, true)}` : `已实现 ${fmtPct(st.realRet, true)}`}
          valueClassName={pnlClass(st.sumRet)}
        />
        <KpiCard label="平均每回合" value={fmtPct(st.avgRet, true)} valueClassName={pnlClass(st.avgRet)} sub={`持仓中 ${st.held} 只`} />
        <KpiCard label="回合胜率" value={fmtPct(st.winRate, false, 1)} sub={`盈 ${st.wins} / 总 ${st.trips}`} />
        <KpiCard
          label="买入通过率"
          value={passRate === null ? '—' : fmtPct(passRate, false, 1)}
          sub={`通过 ${st.executableBuys} / 原始 ${st.totalBuyCandidates}`}
        />
        <KpiCard label="已加载信号" value={rawSignals.length.toLocaleString()} sub={`上限 ${limit} 条`} />
      </div>

      {/* Funnel + Dual Curves */}
      <div className="grid grid-cols-1 lg:grid-cols-12 gap-4">
        <Card title="买入风控闸门拦截漏斗" subtitle="定位哪道闸门过滤了最多机会" className="lg:col-span-5">
          <EChartBox height={205} option={funnelOption} />
        </Card>
        <Card title="拟真收益 vs 纯信号收益曲线" subtitle="量化总仓位上限与重复下单约束带来的收益差" className="lg:col-span-7">
          {analyzed.curves.length >= 2 ? (
            <EChartBox height={205} option={curveOption} />
          ) : (
            <EmptyState text="已完成回合不足，暂无法绘制双曲线对比" />
          )}
        </Card>
      </div>

      {/* Filter Bar + Reason Chips */}
      <Card>
        <div className="flex items-center gap-2.5 flex-wrap">
          <select className="term-select min-w-[170px]" value={clientId} onChange={(e) => setClientId(e.target.value)}>
            <option value="">全部客户</option>
            {clients.map((c) => (
              <option key={c.client_id} value={c.client_id}>{c.name || c.account}</option>
            ))}
          </select>
          <input
            className="term-input w-44"
            placeholder="搜代码或中文名称…"
            value={search}
            onChange={(e) => {
              setSearch(e.target.value);
              if (detailSym && !e.target.value.trim()) setDetailSym(null);
            }}
          />
          <input
            type="number"
            className="term-input font-num w-24"
            min={100}
            max={10000}
            step={500}
            value={limit}
            onChange={(e) => setLimit(Math.max(100, Math.min(10000, Number(e.target.value) || 2000)))}
            title="拉取条数上限"
          />
          <Segmented
            value={pnlMode}
            onChange={setPnlMode}
            size="xs"
            options={[
              { value: 'real', label: '拟真收益' },
              { value: 'signal', label: '信号水平' },
            ]}
          />
          <Button size="xs" variant="primary" loading={isFetching} onClick={() => void refetch()}>
            <RefreshCw className="w-3.5 h-3.5" /> 刷新
          </Button>
          <Switch checked={autoRefresh} onChange={setAutoRefresh} label={<span className="text-xs text-[var(--ink-muted)]">自动刷新</span>} />
          {detailSym && (
            <div className="ml-auto flex items-center gap-2">
              <Button size="xs" variant="accent" onClick={() => openChart({ symbol: detailSym, period: '60m', clientId: clientId || undefined })}>
                <CandlestickChart className="w-3.5 h-3.5" /> 在 K 线图查看
              </Button>
              <Button size="xs" variant="ghost" onClick={() => { setDetailSym(null); setReasonFilter('all'); }}>
                <ArrowLeft className="w-3.5 h-3.5" /> 返回聚合
              </Button>
            </div>
          )}
        </div>

        {/* Interactive Reason Chips (only active in detail mode, shown as live legend in agg mode) */}
        <div className="mt-3 pt-2.5 border-t border-[var(--border)] flex items-center gap-1.5 flex-wrap text-xs">
          <button
            type="button"
            onClick={() => setReasonFilter('all')}
            className={cn(
              'px-2 py-0.5 rounded-[5px] text-[11px] font-semibold border cursor-pointer',
              reasonFilter === 'all' ? 'bg-[var(--accent-bg)] text-[var(--accent)] border-[var(--accent)]/40' : 'text-[var(--ink-muted)] border-[var(--border)]',
            )}
          >
            全部
          </button>
          <button
            type="button"
            onClick={() => setReasonFilter('active')}
            className={cn(
              'px-2 py-0.5 rounded-[5px] text-[11px] font-semibold border cursor-pointer',
              reasonFilter === 'active' ? 'bg-[var(--up-bg)] text-[var(--up)] border-[var(--up-border)]' : 'text-[var(--ink-muted)] border-[var(--border)]',
            )}
          >
            仅有效信号
          </button>
          {(Object.keys(BLOCK_REASON_META) as BlockReasonKey[]).map((k) => {
            const cnt = st.blockedCounts[k];
            const active = reasonFilter === k;
            return (
              <button
                key={k}
                type="button"
                onClick={() => setReasonFilter(active ? 'all' : k)}
                className={cn(
                  'inline-flex items-center gap-1 rounded-[6px] cursor-pointer transition-opacity',
                  active ? 'ring-2 ring-[var(--accent)]/60 opacity-100' : cnt === 0 ? 'opacity-45' : 'opacity-90 hover:opacity-100',
                )}
              >
                <ReasonChip reason={k} compact />
                <span className="font-num text-[10.5px] text-[var(--ink-faint)] pr-1">{cnt}</span>
              </button>
            );
          })}
        </div>
      </Card>

      {/* Virtualized Table */}
      <Card
        title={
          detailSym
            ? `${detailSym} · 完整信号时间线 (${boardOf(detailSym)} · ${scopedRows.length} 条)`
            : `按股票聚合 (${scopedRows.length} 只 · 点击行下钻时间线)`
        }
        noPad
      >
        <div ref={parentRef} className="overflow-auto max-h-[560px]">
          <div className="min-w-[920px]">
            <div className="sticky top-0 z-10 grid grid-cols-[150px_96px_170px_140px_60px_86px_118px_78px_120px] px-3 py-2 bg-[var(--surface-2)] border-b border-[var(--border)] text-[11px] font-semibold text-[var(--ink-muted)] uppercase">
              <span>时间</span>
              <span>客户</span>
              <span>标的</span>
              <span>类别</span>
              <span>方向</span>
              <span className="text-right">价格</span>
              <span className="text-right">{detailSym ? '止损/触发' : '历史条数'}</span>
              <span className="text-right">占比%</span>
              <span className="text-right">{detailSym ? '状态 / 拦截' : '操作'}</span>
            </div>

            {scopedRows.length === 0 ? (
              <EmptyState text="暂无匹配信号" />
            ) : (
              <div style={{ height: `${rowVirtualizer.getTotalSize()}px`, position: 'relative' }}>
                {rowVirtualizer.getVirtualItems().map((vi) => {
                  const item = scopedRows[vi.index];
                  if (!detailSym) {
                    const g = item as { row: SignalRow; count: number; blocked: number };
                    const o = g.row;
                    return (
                      <div
                        key={vi.key}
                        onClick={() => {
                          setDetailSym(o.symbol);
                          setSearch(o.symbol);
                        }}
                        style={{ transform: `translateY(${vi.start}px)`, height: `${vi.size}px` }}
                        className="absolute top-0 left-0 right-0 grid grid-cols-[150px_96px_170px_140px_60px_86px_118px_78px_120px] items-center px-3 border-b border-[var(--border)]/50 text-xs hover:bg-[var(--accent-bg)] cursor-pointer"
                      >
                        <span className="font-num text-[var(--ink-muted)] truncate">{fmtSigTime(o.bar_time)}</span>
                        <span className="text-[var(--ink-muted)] truncate">{clientName(o.client_id)}</span>
                        <span className="truncate">
                          <SymbolLink symbol={o.symbol} name={o.name} clientId={o.client_id} />
                        </span>
                        <span className="truncate font-medium">{sigCategory(o)}</span>
                        <span className={cn('font-semibold', o.side === 'buy' ? 'text-up' : o.side === 'sell' ? 'text-down' : 'text-muted')}>
                          {sideCn(o.side)}
                        </span>
                        <span className="text-right font-num">{o.entry != null ? fmtNum(o.entry) : '—'}</span>
                        <span className="text-right font-num text-[var(--ink-muted)]">
                          {g.count} 条 {g.blocked > 0 ? <span className="text-[var(--ink-faint)]">({g.blocked}拦)</span> : ''}
                        </span>
                        <span className="text-right font-num text-[var(--ink-muted)]">
                          {o.qty_ratio != null ? (o.qty_ratio * 100).toFixed(1) : '—'}
                        </span>
                        <span className="text-right text-[var(--accent)] text-[11px] font-semibold">查看时间线 →</span>
                      </div>
                    );
                  }

                  const o = item as SignalRow;
                  const br = analyzed.reasonMap.get(o);
                  const isBull = o.action === 'state_bull';
                  const isBear = o.action === 'state_bear';
                  const flat = analyzed.flattenSet.has(o);
                  const cp = analyzed.closePnl.get(o);
                  return (
                    <div
                      key={vi.key}
                      style={{ transform: `translateY(${vi.start}px)`, height: `${vi.size}px` }}
                      className={cn(
                        'absolute top-0 left-0 right-0 grid grid-cols-[150px_96px_170px_140px_60px_86px_118px_78px_120px] items-center px-3 border-b border-[var(--border)]/50 text-xs',
                        /* Fixed A-share convention: state_bull = soft RED, state_bear = soft GREEN */
                        isBull && 'bg-[var(--up-bg)]',
                        isBear && 'bg-[var(--down-bg)]',
                        br && 'opacity-60',
                      )}
                    >
                      <span className="font-num text-[var(--ink-muted)] truncate">{fmtSigTime(o.bar_time)}</span>
                      <span className="text-[var(--ink-muted)] truncate">{clientName(o.client_id)}</span>
                      <span className="font-num truncate">{o.symbol} <span className="text-[var(--ink-muted)] font-sans">{o.name || ''}</span></span>
                      <span className="truncate font-medium">
                        {sigCategory(o)}
                        {flat && sigCategory(o) !== '平仓' ? ' · 平仓' : ''}
                      </span>
                      <span className={cn('font-semibold', o.side === 'buy' ? 'text-up' : o.side === 'sell' ? 'text-down' : 'text-muted')}>
                        {sideCn(o.side)}
                      </span>
                      <span className="text-right font-num">{o.entry != null ? fmtNum(o.entry) : '—'}</span>
                      <span className="text-right font-num text-[var(--ink-muted)] truncate">
                        {o.action === 'trail_stop' && o.prev_sl != null
                          ? `${fmtNum(o.prev_sl)}→${fmtNum(o.sl)}`
                          : o.sl != null
                            ? fmtNum(o.sl)
                            : '—'}
                      </span>
                      <span className="text-right font-num text-[var(--ink-muted)]">
                        {o.qty_ratio != null ? (o.qty_ratio * 100).toFixed(1) : '—'}
                      </span>
                      <span className="text-right flex justify-end">
                        {br ? (
                          <ReasonChip reason={br} compact />
                        ) : cp ? (
                          <span className={cn('font-num font-bold text-[11px]', pnlClass(cp.pct))}>
                            {fmtPct(cp.pct, true)}
                          </span>
                        ) : isBull ? (
                          <Badge tone="up">看涨 ▲</Badge>
                        ) : isBear ? (
                          <Badge tone="down">看跌 ▼</Badge>
                        ) : (
                          <Badge tone="neutral">有效</Badge>
                        )}
                      </span>
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        </div>
      </Card>

      <ConfirmDialog
        open={clearOpen}
        onClose={() => setClearOpen(false)}
        onConfirm={async () => {
          const r = await postJson<{ ok: boolean; deleted?: number; msg?: string }>('api/web/signals/clear', { range: clearRange });
          if (r.ok) {
            toast.success(`已清除 ${r.deleted ?? 0} 条信号记录`);
            void refetch();
          } else toast.error(r.msg || '清除失败');
          setClearOpen(false);
        }}
        title="危险操作：清除信号历史"
        description={`确认清除选定范围（${clearRange}）的信号记录？此操作不可撤销。`}
        confirmLabel="确认清除"
      />

      <ConfirmDialog
        open={followConfirm}
        onClose={() => setFollowConfirm(false)}
        onConfirm={async () => {
          await postJson('api/web/follow/toggle', { enabled: true });
          toast.success('已开启跟单模式');
          void refetchFollow();
          setFollowConfirm(false);
        }}
        tone="accent"
        title="开启跟单模式"
        description="数据不足的客户端将自动跟随“分析源”的买卖信号，在各自账户按本地余额、股票池与风控闸门真实下单。确认开启？"
        confirmLabel="确认开启"
      />
    </div>
  );
};
