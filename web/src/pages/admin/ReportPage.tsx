import React, { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Download } from 'lucide-react';
import type * as echarts from 'echarts';
import { getJson } from '@/lib/http';
import { cn, exportCsv, fmtMoney, fmtNum, fmtPct, fmtSigned, pnlClass } from '@/lib/format';
import { computeExtendedStats } from '@/lib/metrics';
import type { CalendarCell, ClientRow, EquityPoint, PositionsDetailResponse, ReportSummary, SymbolPnlRow } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Button, Card, EmptyState, KpiCard, Segmented, SymbolLink } from '@/components/ui/Primitives';
import { EChartBox, chartColors } from '@/components/ui/EChartBox';

export const ReportPage: React.FC = () => {
  const { theme, unitCompact } = useUiStore();
  const yNow = new Date().getFullYear();
  const [clientId, setClientId] = useState('');
  const [calScope, setCalScope] = useState<'year' | 'month' | 'day'>('month');
  const [calYear, setCalYear] = useState(yNow);
  const [calMonth, setCalMonth] = useState(new Date().getMonth() + 1);

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
  });

  const qBase = clientId ? `?clientId=${encodeURIComponent(clientId)}` : '';

  const { data: summary } = useQuery({
    queryKey: ['report-summary', clientId],
    queryFn: () => getJson<ReportSummary>(`api/web/report/summary${qBase}`),
  });

  const { data: equity = [] } = useQuery({
    queryKey: ['equity', clientId || 'global'],
    queryFn: () =>
      clientId
        ? getJson<EquityPoint[]>(`api/web/equity?clientId=${encodeURIComponent(clientId)}`)
        : getJson<EquityPoint[]>('api/web/report/global'),
  });

  const { data: symbols = [] } = useQuery({
    queryKey: ['report-symbols', clientId],
    queryFn: () => getJson<SymbolPnlRow[]>(`api/web/report/symbols${qBase}`),
  });

  const { data: posData } = useQuery({
    queryKey: ['positions', clientId],
    queryFn: () => getJson<PositionsDetailResponse>(`api/web/report/positions${qBase}`),
  });

  const { data: calendar = [] } = useQuery({
    queryKey: ['report-calendar', clientId, calScope, calYear, calMonth],
    queryFn: () => {
      const p = new URLSearchParams({ scope: calScope });
      if (clientId) p.set('clientId', clientId);
      if (calScope !== 'year') p.set('year', String(calYear));
      if (calScope === 'day') p.set('month', String(calMonth));
      return getJson<CalendarCell[]>(`api/web/report/calendar?${p.toString()}`);
    },
  });

  const ext = useMemo(() => computeExtendedStats(equity, symbols), [equity, symbols]);

  // Synchronized Dual Pane ECharts: Equity Curve (top) + Underwater Drawdown (bottom)
  const equityDdOption = useMemo<echarts.EChartsOption>(() => {
    const cc = chartColors(theme);
    const navData = ext.series.map((p) => [p.barTime, p.nav]);
    const ddData = ext.series.map((p) => [p.barTime, p.drawdownPct]);
    return {
      tooltip: {
        trigger: 'axis',
        axisPointer: { link: [{ xAxisIndex: 'all' }], type: 'cross' },
        backgroundColor: cc.tooltipBg,
        borderColor: cc.tooltipBorder,
        textStyle: { color: cc.tooltipText, fontSize: 12 },
      },
      axisPointer: { link: [{ xAxisIndex: 'all' }] },
      grid: [
        { left: 72, right: 20, top: 18, height: '56%' },
        { left: 72, right: 20, top: '72%', height: '20%' },
      ],
      xAxis: [
        {
          type: 'time',
          gridIndex: 0,
          axisLabel: { show: false },
          axisLine: { lineStyle: { color: cc.axis } },
        },
        {
          type: 'time',
          gridIndex: 1,
          axisLabel: { color: cc.text, fontSize: 10.5 },
          axisLine: { lineStyle: { color: cc.axis } },
        },
      ],
      yAxis: [
        {
          type: 'value',
          scale: true,
          gridIndex: 0,
          axisLabel: { color: cc.text, fontSize: 10.5 },
          splitLine: { lineStyle: { color: cc.grid } },
        },
        {
          type: 'value',
          max: 0,
          gridIndex: 1,
          splitNumber: 2,
          axisLabel: { color: cc.text, fontSize: 10, formatter: '{value}%' },
          splitLine: { lineStyle: { color: cc.grid } },
        },
      ],
      series: [
        {
          name: '账户净值',
          type: 'line',
          xAxisIndex: 0,
          yAxisIndex: 0,
          showSymbol: false,
          smooth: true,
          lineStyle: { color: cc.info, width: 2 },
          areaStyle: {
            color: {
              type: 'linear',
              x: 0,
              y: 0,
              x2: 0,
              y2: 1,
              colorStops: [
                { offset: 0, color: `${cc.info}44` },
                { offset: 1, color: `${cc.info}04` },
              ],
            },
          },
          data: navData,
        },
        {
          name: '水下回撤',
          type: 'line',
          xAxisIndex: 1,
          yAxisIndex: 1,
          showSymbol: false,
          lineStyle: { color: cc.down, width: 1.4 },
          areaStyle: { color: `${cc.down}33` },
          data: ddData,
        },
      ],
    };
  }, [ext.series, theme]);

  const maxAbsCalPnl = useMemo(
    () => Math.max(1, ...calendar.map((c) => Math.abs(Number(c.pnl || 0)))),
    [calendar],
  );

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">多维收益报表 (QuantStats 视图)</h2>
          <p className="text-xs text-[var(--ink-faint)]">FIFO 已实现盈亏 + 当前浮盈、水下回撤分析、索提诺/卡玛/盈亏比与收益热力日历</p>
        </div>
        <select className="term-select min-w-[230px]" value={clientId} onChange={(e) => setClientId(e.target.value)}>
          <option value="">全局（所有客户汇总）</option>
          {clients.map((c) => (
            <option key={c.client_id} value={c.client_id}>{c.name || c.account} ({c.account})</option>
          ))}
        </select>
      </div>

      {/* QuantStats KPI Matrix */}
      <div className="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-6 gap-3">
        <KpiCard label="总收益额" value={fmtSigned(summary?.total_return_amount, unitCompact)} valueClassName={pnlClass(summary?.total_return_amount)} />
        <KpiCard label="总收益率" value={fmtPct(summary?.total_return_rate, true)} valueClassName={pnlClass(summary?.total_return_rate)} />
        <KpiCard label="年化 CAGR" value={fmtPct(ext.cagr, true)} valueClassName={pnlClass(ext.cagr)} sub={ext.volatility != null ? `波动 ${fmtPct(ext.volatility)}` : undefined} />
        <KpiCard label="夏普比率" value={summary?.sharpe == null ? '—' : Number(summary.sharpe).toFixed(2)} sub={ext.sortino != null ? `Sortino ${ext.sortino.toFixed(2)}` : undefined} />
        <KpiCard
          label="最大回撤"
          value={summary?.max_drawdown != null ? fmtPct(summary.max_drawdown) : `${ext.maxDrawdownPct}%`}
          sub={`最长水下 ${ext.maxDdDays} 交易日${ext.calmar != null ? ` · Calmar ${ext.calmar.toFixed(2)}` : ''}`}
          valueClassName="text-down"
        />
        <KpiCard
          label="投资胜率"
          value={fmtPct(summary?.win_rate)}
          sub={ext.profitFactor != null ? `盈亏比 ${ext.profitFactor === Infinity ? '∞' : ext.profitFactor.toFixed(2)}` : undefined}
        />
        <KpiCard label="连盈 / 连亏" value={`${summary?.max_consec_win ?? 0} / ${summary?.max_consec_loss ?? 0}`} />
        <KpiCard label="最大单笔盈利" value={fmtSigned(summary?.max_trade_gain, unitCompact)} valueClassName="text-up" />
        <KpiCard label="最大单笔亏损" value={fmtSigned(summary?.max_trade_loss, unitCompact)} valueClassName="text-down" />
        <KpiCard label="成交笔数" value={summary?.trade_count ?? 0} sub={`回合 ${summary?.round_trips ?? 0}`} />
        <KpiCard label="累计手续费" value={fmtMoney(summary?.total_fee, unitCompact)} />
        <KpiCard label="个股覆盖" value={symbols.length} sub={`盈利股 ${symbols.filter((s) => s.total_pnl > 0).length}`} />
      </div>

      {/* Equity + Underwater Drawdown */}
      <Card title="净值曲线与水下回撤（联动缩放）" subtitle="上图为每日收盘净值，下图为相对历史高点的回撤百分比">
        {ext.series.length > 0 ? (
          <EChartBox height={360} option={equityDdOption} />
        ) : (
          <EmptyState text="暂无净值历史序列" />
        )}
      </Card>

      {/* P&L Heatmap Calendar */}
      <Card
        title="收益热力日历"
        subtitle="色块深浅按区间内最大绝对盈亏归一化（A 股红盈绿亏）"
        actions={
          <>
            <Segmented
              value={calScope}
              onChange={setCalScope}
              size="xs"
              options={[
                { value: 'year', label: '按年' },
                { value: 'month', label: '按月' },
                { value: 'day', label: '按日' },
              ]}
            />
            {calScope !== 'year' && (
              <select className="term-select text-xs h-7 py-0" value={calYear} onChange={(e) => setCalYear(Number(e.target.value))}>
                {[0, 1, 2, 3].map((d) => (
                  <option key={d} value={yNow - d}>{yNow - d} 年</option>
                ))}
              </select>
            )}
            {calScope === 'day' && (
              <select className="term-select text-xs h-7 py-0" value={calMonth} onChange={(e) => setCalMonth(Number(e.target.value))}>
                {Array.from({ length: 12 }, (_, i) => i + 1).map((m) => (
                  <option key={m} value={m}>{m} 月</option>
                ))}
              </select>
            )}
          </>
        }
      >
        {calendar.length === 0 ? (
          <EmptyState text="该区间暂无收益数据" />
        ) : (
          <div className="grid grid-cols-2 sm:grid-cols-4 md:grid-cols-6 xl:grid-cols-7 gap-2">
            {calendar.map((c, i) => {
              const v = Number(c.pnl || 0);
              const ratio = Math.min(1, Math.abs(v) / maxAbsCalPnl);
              const bg =
                v > 0
                  ? `rgba(240, 82, 82, ${0.08 + ratio * 0.26})`
                  : v < 0
                    ? `rgba(34, 197, 139, ${0.08 + ratio * 0.26})`
                    : 'var(--surface-2)';
              const bd =
                v > 0
                  ? `rgba(240, 82, 82, ${0.22 + ratio * 0.35})`
                  : v < 0
                    ? `rgba(34, 197, 139, ${0.22 + ratio * 0.35})`
                    : 'var(--border)';
              return (
                <div
                  key={c.key || i}
                  style={{ backgroundColor: bg, borderColor: bd }}
                  className="rounded-[8px] border px-3 py-2"
                >
                  <div className="text-[11px] text-[var(--ink-muted)] font-num">{c.label}</div>
                  <div className={cn('font-num text-sm font-bold mt-0.5', pnlClass(v))}>
                    {fmtSigned(v, unitCompact, 0)}
                  </div>
                  <div className={cn('font-num text-[11px]', pnlClass(v))}>
                    {c.rate != null ? fmtPct(c.rate, true) : '—'}
                  </div>
                </div>
              );
            })}
          </div>
        )}
      </Card>

      {/* Account Summary */}
      <Card title="账户汇总" noPad>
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
                  <td className={cn('text-right font-num', pnlClass(posData.total.pnl_total))}>{fmtSigned(posData.total.pnl_total, unitCompact)}</td>
                  <td className={cn('text-right font-num', pnlClass(posData.total.pnl_day))}>{fmtSigned(posData.total.pnl_day, unitCompact)}</td>
                  <td className={cn('text-right font-num', pnlClass(posData.total.pos_pnl))}>{fmtSigned(posData.total.pos_pnl, unitCompact)}</td>
                </tr>
              )}
              {!(posData?.accounts?.length) && (
                <tr>
                  <td colSpan={6}><EmptyState text="暂无账户数据" /></td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </Card>

      {/* FIFO Symbol P&L */}
      <Card
        title={`个股历史盈亏 · FIFO (${symbols.length})`}
        actions={
          <Button
            size="xs"
            variant="ghost"
            onClick={() =>
              exportCsv(
                `symbol_pnl_${new Date().toISOString().slice(0, 10)}.csv`,
                ['代码', '名称', '回合', '胜率%', '已实现盈亏', '当前浮盈', '合计盈亏'],
                symbols.map((s) => [
                  s.symbol,
                  s.name || '',
                  s.round_trips,
                  s.win_rate != null ? (s.win_rate * 100).toFixed(1) : '',
                  s.realized_pnl,
                  s.unrealized_pnl ?? '',
                  s.total_pnl,
                ]),
              )
            }
          >
            <Download className="w-3.5 h-3.5" /> 导出 CSV
          </Button>
        }
        noPad
      >
        <div className="overflow-x-auto max-h-[460px]">
          <table className="term-table">
            <thead>
              <tr>
                <th>标的</th>
                <th className="text-right">回合</th>
                <th className="text-right">胜率</th>
                <th className="text-right">已实现盈亏</th>
                <th className="text-right">当前浮盈</th>
                <th className="text-right">合计盈亏</th>
              </tr>
            </thead>
            <tbody>
              {symbols.map((s) => (
                <tr key={s.symbol}>
                  <td><SymbolLink symbol={s.symbol} name={s.name} clientId={clientId || undefined} /></td>
                  <td className="text-right font-num">{s.round_trips}</td>
                  <td className="text-right font-num">{s.win_rate == null ? '—' : fmtPct(s.win_rate, false, 1)}</td>
                  <td className={cn('text-right font-num', pnlClass(s.realized_pnl))}>{fmtSigned(s.realized_pnl, unitCompact)}</td>
                  <td className={cn('text-right font-num', pnlClass(s.unrealized_pnl))}>
                    {s.unrealized_pnl == null ? '—' : fmtSigned(s.unrealized_pnl, unitCompact)}
                  </td>
                  <td className={cn('text-right font-num font-bold', pnlClass(s.total_pnl))}>
                    {fmtSigned(s.total_pnl, unitCompact)}
                  </td>
                </tr>
              ))}
              {symbols.length === 0 && (
                <tr>
                  <td colSpan={6}><EmptyState text="暂无个股盈亏记录" /></td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </Card>
    </div>
  );
};
