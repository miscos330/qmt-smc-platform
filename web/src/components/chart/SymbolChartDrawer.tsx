import React, { useEffect, useMemo, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { init, dispose, type Chart, type KLineData } from 'klinecharts';
import {
  X,
  Maximize2,
  Minimize2,
  RefreshCw,
  Columns2,
  Square,
  Database,
  AlertCircle,
  Layers,
  Loader2,
} from 'lucide-react';
import { getJson } from '@/lib/http';
import { boardOf, cn, fmtNum, fmtSigTime, fmtTime, planKindCn, pnlClass, sigTimeToMs } from '@/lib/format';
import { sigCategory } from '@/lib/signals';
import type { MarketBarsResponse, OhlcvBar } from '@/lib/types';
import { useUiStore, type ChartPeriod } from '@/stores/useUiStore';
import { Badge, Button, Segmented } from '@/components/ui/Primitives';
import { ensureSmcOverlaysRegistered } from './klineOverlays';

interface LayerToggles {
  ma: boolean;
  ob: boolean;
  fvg: boolean;
  struct: boolean;
  atr: boolean;
  trades: boolean;
  plans: boolean;
  macd: boolean;
}

const PERIOD_OPTIONS: Array<{ value: ChartPeriod; label: string }> = [
  { value: 'timeline', label: '分时' },
  { value: '1m', label: '1m' },
  { value: '15m', label: '15m' },
  { value: '60m', label: '60m' },
  { value: '1d', label: '日K' },
];

function snapTimestamp(bars: OhlcvBar[], targetMs: number): OhlcvBar | null {
  if (!bars.length || targetMs <= 0) return null;
  if (targetMs < bars[0].timestamp - 86_400_000 * 3) return null;
  if (targetMs > bars[bars.length - 1].timestamp + 86_400_000 * 3) return null;
  let lo = 0;
  let hi = bars.length - 1;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (bars[mid].timestamp < targetMs) lo = mid + 1;
    else hi = mid;
  }
  if (lo > 0 && Math.abs(bars[lo - 1].timestamp - targetMs) < Math.abs(bars[lo].timestamp - targetMs)) {
    return bars[lo - 1];
  }
  return bars[lo];
}

const KLineCanvasPane: React.FC<{
  data?: MarketBarsResponse;
  period: ChartPeriod;
  loading: boolean;
  layers: LayerToggles;
  theme: 'dark' | 'light';
  title?: string;
}> = ({ data, period, loading, layers, theme, title }) => {
  const hostRef = useRef<HTMLDivElement | null>(null);
  const chartRef = useRef<Chart | null>(null);
  const macdIdRef = useRef<string | null>(null);

  useEffect(() => {
    ensureSmcOverlaysRegistered();
    const el = hostRef.current;
    if (!el) return;
    const chart = init(el, {
      locale: 'zh-CN',
      timezone: 'Asia/Shanghai',
    });
    chartRef.current = chart;
    if (chart) {
      chart.createIndicator('VOL', false, { height: 76 });
    }
    const ro = new ResizeObserver(() => {
      chartRef.current?.resize();
    });
    ro.observe(el);
    return () => {
      ro.disconnect();
      if (hostRef.current) dispose(hostRef.current);
      chartRef.current = null;
      macdIdRef.current = null;
    };
  }, []);

  // Apply theme & candle style (STRICT A-share: RED=UP, GREEN=DOWN)
  useEffect(() => {
    const chart = chartRef.current;
    if (!chart) return;
    const isDark = theme === 'dark';
    const up = isDark ? '#f05252' : '#dc2626';
    const down = isDark ? '#22c58b' : '#059669';
    const grid = isDark ? 'rgba(148,163,184,0.08)' : 'rgba(15,23,42,0.07)';
    const axis = isDark ? 'rgba(148,163,184,0.22)' : 'rgba(15,23,42,0.20)';
    const text = isDark ? '#8fa1b7' : '#475569';
    const tooltipBg = isDark ? 'rgba(20, 27, 37, 0.92)' : 'rgba(255, 255, 255, 0.95)';

    chart.setStyles({
      grid: {
        show: true,
        horizontal: { show: true, size: 1, color: grid, style: 'dashed' as never },
        vertical: { show: true, size: 1, color: grid, style: 'dashed' as never },
      },
      candle: {
        type: (period === 'timeline' ? 'area' : 'candle_solid') as never,
        bar: {
          upColor: up,
          downColor: down,
          noChangeColor: text,
          upBorderColor: up,
          downBorderColor: down,
          noChangeBorderColor: text,
          upWickColor: up,
          downWickColor: down,
          noChangeWickColor: text,
        },
        area: {
          lineSize: 2,
          lineColor: isDark ? '#38bdf8' : '#0284c7',
          value: 'close',
          backgroundColor: [
            { offset: 0, color: isDark ? 'rgba(56,189,248,0.02)' : 'rgba(2,132,199,0.02)' },
            { offset: 1, color: isDark ? 'rgba(56,189,248,0.24)' : 'rgba(2,132,199,0.20)' },
          ],
        },
        priceMark: {
          show: true,
          high: { show: true, color: text, textSize: 10 },
          low: { show: true, color: text, textSize: 10 },
          last: {
            show: true,
            upColor: up,
            downColor: down,
            noChangeColor: text,
            line: { show: true, style: 'dashed' as never, size: 1 },
          },
        },
        tooltip: {
          showRule: 'always' as never,
          showType: 'standard' as never,
          custom: [
            { title: '时间 ', value: '{time}' },
            { title: '开 ', value: '{open}' },
            { title: '高 ', value: '{high}' },
            { title: '低 ', value: '{low}' },
            { title: '收 ', value: '{close}' },
            { title: '量 ', value: '{volume}' },
          ],
          text: { size: 11, color: text, family: 'JetBrains Mono, ui-monospace, monospace' },
          rect: { color: tooltipBg, borderColor: axis },
        },
      },
      indicator: {
        bars: [{ upColor: `${up}aa`, downColor: `${down}aa`, noChangeColor: `${text}88` }] as never,
        lines: [
          { color: '#e2bd62', size: 1.2 }, // MA5
          { color: '#38bdf8', size: 1.2 }, // MA50
          { color: '#c084fc', size: 1.4 }, // MA200
        ] as never,
      },
      xAxis: { axisLine: { color: axis }, tickLine: { color: axis }, tickText: { color: text, size: 10.5 } },
      yAxis: { axisLine: { color: axis }, tickLine: { color: axis }, tickText: { color: text, size: 10.5 } },
      separator: { size: 1, color: axis },
      crosshair: {
        horizontal: { line: { color: text, size: 1 }, text: { backgroundColor: isDark ? '#273447' : '#334155' } },
        vertical: { line: { color: text, size: 1 }, text: { backgroundColor: isDark ? '#273447' : '#334155' } },
      },
    });
  }, [theme, period]);

  // Toggle MA & MACD indicators
  useEffect(() => {
    const chart = chartRef.current;
    if (!chart) return;
    chart.removeIndicator('candle_pane', 'MA');
    if (layers.ma && period !== 'timeline') {
      chart.createIndicator({ name: 'MA', calcParams: [5, 50, 200] }, true, { id: 'candle_pane' });
    }
    if (layers.macd && !macdIdRef.current) {
      macdIdRef.current = chart.createIndicator('MACD', false, { height: 78 }) || null;
    } else if (!layers.macd && macdIdRef.current) {
      chart.removeIndicator(macdIdRef.current, 'MACD');
      macdIdRef.current = null;
    }
  }, [layers.ma, layers.macd, period]);

  // Apply OHLCV data + SMC/ICT overlays
  useEffect(() => {
    const chart = chartRef.current;
    if (!chart) return;
    chart.removeOverlay({ groupId: 'smc_auto' });
    const bars = data?.bars || [];
    if (!bars.length) {
      chart.applyNewData([]);
      return;
    }

    const kdata: KLineData[] = bars.map((b) => ({
      timestamp: b.timestamp,
      open: b.open,
      high: b.high,
      low: b.low,
      close: b.close,
      volume: b.volume,
    }));
    chart.setPriceVolumePrecision(2, 0);
    chart.applyNewData(kdata);

    if (period === 'timeline') return;

    const firstTs = bars[0].timestamp;
    const lastTs = bars[bars.length - 1].timestamp;

    // Order Blocks
    if (layers.ob) {
      for (const ob of data?.obs || []) {
        const sBar = snapTimestamp(bars, Math.max(firstTs, ob.start_ts));
        const eBar = snapTimestamp(bars, Math.min(lastTs, ob.end_ts || lastTs));
        if (!sBar || !eBar) continue;
        chart.createOverlay({
          name: 'smcZoneBox',
          groupId: 'smc_auto',
          lock: true,
          visible: true,
          points: [
            { timestamp: sBar.timestamp, value: ob.top },
            { timestamp: eBar.timestamp, value: ob.bottom },
          ],
          extendData: {
            kind: 'ob',
            bull: ob.bull,
            active: ob.active,
            breaker: ob.breaker,
            label: `${ob.bull ? 'OB+' : 'OB-'}${ob.breaker ? ' (破)' : ''}`,
          },
        });
      }
    }

    // Fair Value Gaps
    if (layers.fvg) {
      for (const fg of data?.fvgs || []) {
        const sBar = snapTimestamp(bars, Math.max(firstTs, fg.start_ts));
        const eBar = snapTimestamp(bars, Math.min(lastTs, fg.end_ts || lastTs));
        if (!sBar || !eBar) continue;
        chart.createOverlay({
          name: 'smcZoneBox',
          groupId: 'smc_auto',
          lock: true,
          points: [
            { timestamp: sBar.timestamp, value: fg.top },
            { timestamp: eBar.timestamp, value: fg.bottom },
          ],
          extendData: {
            kind: 'fvg',
            bull: fg.bull,
            active: fg.active,
            label: fg.active ? (fg.bull ? 'FVG+' : 'FVG-') : 'FVG(补)',
          },
        });
      }
    }

    // BOS / CHoCH / MSS lines
    if (layers.struct) {
      for (const st of data?.structures || []) {
        const sBar = snapTimestamp(bars, Math.max(firstTs, st.start_ts));
        const eBar = snapTimestamp(bars, Math.min(lastTs, st.end_ts));
        if (!sBar || !eBar) continue;
        chart.createOverlay({
          name: 'smcStructLine',
          groupId: 'smc_auto',
          lock: true,
          points: [
            { timestamp: sBar.timestamp, value: st.level },
            { timestamp: eBar.timestamp, value: st.level },
          ],
          extendData: {
            label: `${st.scale === 'swing' ? 'S·' : ''}${st.kind}`,
            bull: st.bull,
            scale: st.scale,
          },
        });
      }
    }

    // ATR trailing stop polyline (last 100 bars to stay clean)
    if (layers.atr && (data?.atr || []).length > 5) {
      const slice = (data?.atr || []).slice(-100);
      chart.createOverlay({
        name: 'smcAtrLine',
        groupId: 'smc_auto',
        lock: true,
        points: slice.map((a) => ({ timestamp: a.timestamp, value: a.stop_long })),
      });
    }

    // Pending FVG / price-trigger plans
    if (layers.plans) {
      for (const pl of (data?.plans || []).slice(0, 8)) {
        if (!pl.target || Number(pl.target) <= 0) continue;
        chart.createOverlay({
          name: 'smcPlanLine',
          groupId: 'smc_auto',
          lock: true,
          points: [{ timestamp: lastTs, value: Number(pl.target) }],
          extendData: {
            label: `${pl.side === 'sell' ? '计划卖' : '计划买'} ${planKindCn(pl.kind)} @${fmtNum(pl.target)}`,
            side: pl.side,
          },
        });
      }
    }

    // Strategy Signals / Orders / Backtest trade pins
    if (layers.trades) {
      const bt = data?.backtest_signals || [];
      if (bt.length > 0) {
        for (const s of bt.slice(-60)) {
          const ms = sigTimeToMs(s.bar_time);
          const bar = snapTimestamp(bars, ms);
          if (!bar) continue;
          const isBuy = s.action === 'entry' || s.action === 'add';
          const isExit = s.action === 'close' || s.action === 'stop_loss' || s.action === 'take_profit';
          if (!isBuy && !isExit) continue;
          chart.createOverlay({
            name: 'smcTradePin',
            groupId: 'smc_auto',
            lock: true,
            points: [{ timestamp: bar.timestamp, value: isBuy ? bar.low : bar.high }],
            extendData: {
              text: isBuy ? 'B·回测' : 'S·回测',
              color: isBuy ? '#f05252' : '#22c58b',
              bg: isBuy ? 'rgba(220,38,38,0.88)' : 'rgba(5,150,105,0.88)',
              direction: isBuy ? 'up' : 'down',
            },
          });
        }
      } else {
        for (const s of (data?.signals || []).slice(0, 60)) {
          const isBuy = s.action === 'entry' || s.action === 'add' || s.action === 'dt_buy';
          const isSell = s.action === 'close' || s.action === 'stop_loss' || s.action === 'take_profit' || s.action === 'dt_sell';
          if (!isBuy && !isSell) continue;
          const bar = snapTimestamp(bars, sigTimeToMs(s.bar_time));
          if (!bar) continue;
          const blocked = Boolean(s.blocked_reason);
          chart.createOverlay({
            name: 'smcTradePin',
            groupId: 'smc_auto',
            lock: true,
            points: [{ timestamp: bar.timestamp, value: isBuy ? bar.low : bar.high }],
            extendData: {
              text: blocked ? `×${s.blocked_reason}` : s.action === 'dt_buy' ? 'T买' : s.action === 'dt_sell' ? 'T卖' : isBuy ? '买' : '卖',
              color: blocked ? '#94a3b8' : isBuy ? '#f05252' : '#22c58b',
              bg: blocked ? 'rgba(30,41,59,0.85)' : isBuy ? 'rgba(220,38,38,0.86)' : 'rgba(5,150,105,0.86)',
              direction: isBuy ? 'up' : 'down',
              blocked,
            },
          });
        }
      }
    }
  }, [data, layers, period]);

  return (
    <div className="relative flex-1 min-h-[340px] flex flex-col bg-[var(--chart-bg)] border border-[var(--border)] rounded-[10px] overflow-hidden">
      {title && (
        <div className="px-3 py-1 text-[11px] font-semibold text-[var(--ink-muted)] border-b border-[var(--border)] bg-[var(--surface)]/70 flex items-center justify-between">
          <span>{title}</span>
          <span className="font-num text-[10.5px] text-[var(--ink-faint)]">{data?.bars?.length ?? 0} bars</span>
        </div>
      )}
      <div ref={hostRef} className="flex-1 w-full min-h-[300px]" />
      {loading && (
        <div className="absolute inset-0 flex items-center justify-center bg-black/35 backdrop-blur-[1px]">
          <div className="flex items-center gap-2 px-3.5 py-2 rounded-lg bg-[var(--surface)] border border-[var(--border-strong)] text-xs">
            <Loader2 className="w-4 h-4 animate-spin text-[var(--accent)]" />
            <span>拉取 K 线与 SMC/ICT 结构…</span>
          </div>
        </div>
      )}
      {!loading && (!data || data.bars.length === 0) && (
        <div className="absolute inset-0 flex flex-col items-center justify-center p-6 text-center bg-[var(--chart-bg)]/95">
          <AlertCircle className="w-8 h-8 text-[var(--warn)] mb-2 opacity-80" />
          <div className="text-sm font-semibold text-[var(--ink)]">暂无可用行情 K 线</div>
          <p className="text-xs text-[var(--ink-muted)] mt-1 max-w-[420px] leading-relaxed">
            {data?.msg || '当前无在线 QMT 客户端且公开行情源不可达。系统不会伪造 K 线数据，请确认客户端在线或网络连通后点击刷新。'}
          </p>
        </div>
      )}
    </div>
  );
};

export const SymbolChartDrawer: React.FC = () => {
  const { activeChart, closeChart, theme } = useUiStore();
  const [period, setPeriod] = useState<ChartPeriod>('60m');
  const [splitMtf, setSplitMtf] = useState(false);
  const [fullscreen, setFullscreen] = useState(false);
  const [forceTick, setForceTick] = useState(0);
  const [layers, setLayers] = useState<LayerToggles>({
    ma: true,
    ob: true,
    fvg: true,
    struct: true,
    atr: false,
    trades: true,
    plans: true,
    macd: false,
  });

  useEffect(() => {
    if (activeChart?.period) setPeriod(activeChart.period);
  }, [activeChart?.symbol, activeChart?.period]);

  useEffect(() => {
    if (!activeChart) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') closeChart();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [activeChart, closeChart]);

  const queryParams = useMemo(() => {
    if (!activeChart) return '';
    const p = new URLSearchParams({ symbol: activeChart.symbol, period, limit: '240' });
    if (activeChart.clientId) p.set('clientId', activeChart.clientId);
    if (activeChart.backtestRunId) p.set('backtestRunId', activeChart.backtestRunId);
    if (forceTick > 0) p.set('force', 'true');
    return p.toString();
  }, [activeChart, period, forceTick]);

  const { data: mainData, isFetching: mainLoading, refetch } = useQuery({
    queryKey: ['market-bars', activeChart?.symbol, period, activeChart?.clientId || '', activeChart?.backtestRunId || '', forceTick],
    queryFn: () => getJson<MarketBarsResponse>(`api/web/market/bars?${queryParams}`),
    enabled: Boolean(activeChart),
    staleTime: 25_000,
  });

  const { data: d1Data, isFetching: d1Loading } = useQuery({
    queryKey: ['market-bars-d1', activeChart?.symbol, activeChart?.clientId || '', forceTick],
    queryFn: () => {
      const p = new URLSearchParams({ symbol: activeChart!.symbol, period: '1d', limit: '200' });
      if (activeChart?.clientId) p.set('clientId', activeChart.clientId);
      return getJson<MarketBarsResponse>(`api/web/market/bars?${p.toString()}`);
    },
    enabled: Boolean(activeChart && splitMtf),
    staleTime: 60_000,
  });

  if (!activeChart) return null;

  const bars = mainData?.bars || [];
  const lastBar = bars.length ? bars[bars.length - 1] : null;
  const prevBar = bars.length > 1 ? bars[bars.length - 2] : null;
  const chg = lastBar && prevBar && prevBar.close > 0 ? (lastBar.close - prevBar.close) / prevBar.close : null;

  const toggleLayer = (k: keyof LayerToggles) => setLayers((s) => ({ ...s, [k]: !s[k] }));

  const sourceBadge =
    mainData?.source === 'qmt_live' ? (
      <Badge tone="down" title={`来自在线客户端 ${mainData.source_client || ''}`}>
        <Database className="w-3 h-3" /> QMT 实盘同源
      </Badge>
    ) : mainData?.source === 'public_eastmoney' ? (
      <Badge tone="info" title={mainData.msg || '东财公开前复权行情'}>
        <Database className="w-3 h-3" /> 公开复权缓存
      </Badge>
    ) : (
      <Badge tone="warn">暂无行情源</Badge>
    );

  const layerItems: Array<{ key: keyof LayerToggles; label: string; dot: string }> = [
    { key: 'ma', label: 'MA5/50/200', dot: '#e2bd62' },
    { key: 'ob', label: `OB (${mainData?.obs?.length ?? 0})`, dot: '#f05252' },
    { key: 'fvg', label: `FVG (${mainData?.fvgs?.length ?? 0})`, dot: '#facc15' },
    { key: 'struct', label: `BOS/CHoCH (${mainData?.structures?.length ?? 0})`, dot: '#22c58b' },
    { key: 'atr', label: 'ATR止损轨', dot: '#f59e0b' },
    { key: 'plans', label: `计划线 (${mainData?.plans?.length ?? 0})`, dot: '#a78bfa' },
    { key: 'trades', label: activeChart.backtestRunId ? '回测买卖点' : '信号点', dot: '#38bdf8' },
    { key: 'macd', label: 'MACD', dot: '#94a3b8' },
  ];

  return (
    <div
      className="fixed inset-0 z-50 flex justify-end bg-black/55 backdrop-blur-[2px]"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) closeChart();
      }}
    >
      <div
        className={cn(
          'h-full bg-[var(--bg-elevated)] border-l border-[var(--border-strong)] shadow-[var(--shadow-lg)] flex flex-col transition-all duration-200',
          fullscreen ? 'w-screen' : 'w-full max-w-[1180px]',
        )}
      >
        {/* Header */}
        <div className="px-4 py-3 border-b border-[var(--border)] flex items-center justify-between gap-3 flex-wrap">
          <div className="flex items-center gap-3 min-w-0 flex-wrap">
            <div>
              <div className="flex items-center gap-2">
                <span className="font-num text-base font-extrabold text-[var(--ink)]">{activeChart.symbol}</span>
                <span className="text-sm font-semibold text-[var(--accent)]">
                  {mainData?.name || activeChart.name || ''}
                </span>
                <Badge tone="neutral">{boardOf(activeChart.symbol)}</Badge>
                {sourceBadge}
                {activeChart.backtestRunId && <Badge tone="accent">回测模式</Badge>}
              </div>
              {lastBar && (
                <div className="font-num text-xs mt-0.5 flex items-center gap-3 text-[var(--ink-muted)]">
                  <span className={cn('text-sm font-bold', pnlClass(chg))}>{fmtNum(lastBar.close)}</span>
                  {chg !== null && (
                    <span className={pnlClass(chg)}>
                      {chg >= 0 ? '+' : ''}
                      {(chg * 100).toFixed(2)}%
                    </span>
                  )}
                  <span>高 {fmtNum(lastBar.high)}</span>
                  <span>低 {fmtNum(lastBar.low)}</span>
                  <span className="hidden sm:inline text-[var(--ink-faint)]">
                    更新 {fmtTime(mainData?.fetched_at)}
                  </span>
                </div>
              )}
            </div>
          </div>

          <div className="flex items-center gap-1.5 flex-wrap">
            <Segmented value={period} onChange={setPeriod} options={PERIOD_OPTIONS} size="xs" />
            <Button
              size="xs"
              variant={splitMtf ? 'accent' : 'ghost'}
              onClick={() => setSplitMtf((v) => !v)}
              title="双周期并排联动（日K + 当前周期）"
            >
              {splitMtf ? <Columns2 className="w-3.5 h-3.5" /> : <Square className="w-3.5 h-3.5" />}
              <span className="hidden sm:inline">D1 双屏</span>
            </Button>
            <Button
              size="xs"
              variant="ghost"
              onClick={() => {
                setForceTick((n) => n + 1);
                void refetch();
              }}
              title="强制绕过缓存重新拉取"
            >
              <RefreshCw className={cn('w-3.5 h-3.5', mainLoading && 'animate-spin')} />
            </Button>
            <Button
              size="xs"
              variant="ghost"
              onClick={() => setFullscreen((v) => !v)}
              title={fullscreen ? '退出全屏' : '全屏看盘'}
            >
              {fullscreen ? <Minimize2 className="w-3.5 h-3.5" /> : <Maximize2 className="w-3.5 h-3.5" />}
            </Button>
            <Button size="xs" variant="ghost" onClick={closeChart} aria-label="关闭抽屉">
              <X className="w-4 h-4" />
            </Button>
          </div>
        </div>

        {/* Overlay Toggle Strip */}
        <div className="px-4 py-2 border-b border-[var(--border)] bg-[var(--surface)]/60 flex items-center gap-1.5 flex-wrap text-xs">
          <span className="inline-flex items-center gap-1 text-[11px] font-semibold text-[var(--ink-faint)] mr-1">
            <Layers className="w-3.5 h-3.5" /> SMC/ICT 图层
          </span>
          {layerItems.map((it) => {
            const on = layers[it.key];
            return (
              <button
                key={it.key}
                type="button"
                onClick={() => toggleLayer(it.key)}
                className={cn(
                  'inline-flex items-center gap-1.5 px-2 py-0.5 rounded-[6px] text-[11px] font-medium border cursor-pointer transition-colors',
                  on
                    ? 'bg-[var(--surface-2)] text-[var(--ink)] border-[var(--border-strong)]'
                    : 'bg-transparent text-[var(--ink-faint)] border-[var(--border)] opacity-60 hover:opacity-100',
                )}
              >
                <span className="w-2 h-2 rounded-full" style={{ backgroundColor: it.dot }} />
                <span>{it.label}</span>
              </button>
            );
          })}
        </div>

        {/* Main Body: Chart(s) + Right Inspector */}
        <div className="flex-1 min-h-0 flex flex-col lg:flex-row gap-3 p-3 overflow-hidden">
          <div className={cn('flex-1 min-h-0 grid gap-3', splitMtf ? 'grid-cols-1 xl:grid-cols-2' : 'grid-cols-1')}>
            {splitMtf && (
              <KLineCanvasPane
                data={d1Data}
                period="1d"
                loading={d1Loading}
                layers={layers}
                theme={theme}
                title="日线大周期 (D1 · 趋势与大级别 OB/FVG)"
              />
            )}
            <KLineCanvasPane
              data={mainData}
              period={period}
              loading={mainLoading}
              layers={layers}
              theme={theme}
              title={splitMtf ? `当前周期 (${period.toUpperCase()})` : undefined}
            />
          </div>

          {/* Right Structure & Signal Inspector */}
          <aside className="w-full lg:w-[270px] shrink-0 bg-[var(--surface)] border border-[var(--border)] rounded-[10px] flex flex-col max-h-[240px] lg:max-h-none overflow-hidden">
            <div className="px-3 py-2 border-b border-[var(--border)] text-xs font-semibold text-[var(--ink)] flex items-center justify-between">
              <span>结构 & 近期信号</span>
              <span className="font-num text-[10.5px] text-[var(--ink-faint)]">
                活跃 OB {mainData?.obs?.filter((o) => o.active).length ?? 0} · FVG{' '}
                {mainData?.fvgs?.filter((f) => f.active).length ?? 0}
              </span>
            </div>
            <div className="flex-1 overflow-y-auto divide-y divide-[var(--border)] text-[11.5px]">
              {(mainData?.plans || []).length > 0 && (
                <div className="p-2.5 space-y-1.5">
                  <div className="text-[10.5px] font-semibold text-violet-400">待执行计划 ({mainData!.plans.length})</div>
                  {mainData!.plans.slice(0, 5).map((p) => (
                    <div key={p.plan_id} className="p-1.5 rounded bg-[var(--bg)] border border-[var(--border)]">
                      <div className="flex justify-between font-num">
                        <span className={p.side === 'buy' ? 'text-up font-semibold' : 'text-down font-semibold'}>
                          {p.side === 'buy' ? '买' : '卖'} · {planKindCn(p.kind)}
                        </span>
                        <span>@{fmtNum(p.target)}</span>
                      </div>
                      {p.stop != null && <div className="text-[10.5px] text-[var(--ink-faint)]">止损放弃 @{fmtNum(p.stop)}</div>}
                    </div>
                  ))}
                </div>
              )}

              <div className="p-2.5 space-y-1.5">
                <div className="text-[10.5px] font-semibold text-[var(--ink-faint)]">
                  活跃供需区 (OB / FVG)
                </div>
                {[...(mainData?.obs || []).filter((x) => x.active).slice(-4), ...(mainData?.fvgs || []).filter((x) => x.active).slice(-4)].map(
                  (z, idx) => (
                    <div key={idx} className="flex items-center justify-between font-num text-[11px] py-0.5">
                      <span className={z.bull ? 'text-up font-semibold' : 'text-down font-semibold'}>
                        {z.type.toUpperCase()} {z.bull ? '多' : '空'}
                      </span>
                      <span className="text-[var(--ink-muted)]">
                        {fmtNum(z.bottom)} – {fmtNum(z.top)}
                      </span>
                    </div>
                  ),
                )}
                {!(mainData?.obs?.some((x) => x.active) || mainData?.fvgs?.some((x) => x.active)) && (
                  <div className="text-[11px] text-[var(--ink-faint)]">当前区间无未回补区域</div>
                )}
              </div>

              <div className="p-2.5 space-y-1.5">
                <div className="text-[10.5px] font-semibold text-[var(--ink-faint)]">
                  近期策略信号 ({mainData?.signals?.length ?? 0})
                </div>
                {(mainData?.signals || []).slice(0, 14).map((s, i) => (
                  <div key={i} className="py-1 border-b border-[var(--border)]/50 last:border-0">
                    <div className="flex items-center justify-between gap-1">
                      <span className={cn('font-semibold', s.side === 'buy' ? 'text-up' : s.side === 'sell' ? 'text-down' : 'text-muted')}>
                        {sigCategory(s)}
                      </span>
                      <span className="font-num">{s.entry != null ? fmtNum(s.entry) : '—'}</span>
                    </div>
                    <div className="flex items-center justify-between text-[10.5px] text-[var(--ink-faint)] font-num mt-0.5">
                      <span>{fmtSigTime(s.bar_time).slice(5, 16)}</span>
                      {s.blocked_reason && <span className="text-[var(--warn)]">拦:{s.blocked_reason}</span>}
                    </div>
                  </div>
                ))}
                {!(mainData?.signals?.length) && (
                  <div className="text-[11px] text-[var(--ink-faint)]">暂无历史信号记录</div>
                )}
              </div>
            </div>
          </aside>
        </div>
      </div>
    </div>
  );
};
