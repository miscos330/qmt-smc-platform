import React, { useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { CandlestickChart, EyeOff, LogOut, Moon, Sun } from 'lucide-react';
import type * as echarts from 'echarts';
import { getJson, postJson } from '@/lib/http';
import { cn, fmtMoney, fmtPct, fmtSigned, pnlClass } from '@/lib/format';
import type { AuthMe, CalendarCell, ReportSummary, SymbolPnlRow } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Badge, Button, Card, EmptyState, KpiCard, Segmented } from '@/components/ui/Primitives';
import { EChartBox, chartColors } from '@/components/ui/EChartBox';

export const AdvisorPortalPage: React.FC<{ user: AuthMe }> = ({ user }) => {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const { theme, toggleTheme } = useUiStore();
  const [tab, setTab] = useState<'home' | 'report'>('home');
  const yr = new Date().getFullYear();

  const { data: me } = useQuery({
    queryKey: ['advisor', 'me'],
    queryFn: () =>
      getJson<{
        ok: boolean;
        aggregate?: { total_asset?: number; pnl_total?: number; pnl_day?: number; client_count?: number };
        clients?: Array<{ display_name: string; total_asset: number; pnl_total: number; pnl_day: number }>;
      }>('api/web/advisor/me'),
  });

  const { data: summary } = useQuery({
    queryKey: ['advisor', 'summary'],
    queryFn: () => getJson<ReportSummary>('api/web/advisor/summary'),
    enabled: tab === 'report',
  });

  const { data: equity } = useQuery({
    queryKey: ['advisor', 'equity'],
    queryFn: () => getJson<{ series?: Array<{ day: string; total_asset: number; pnl_total: number }> }>('api/web/advisor/equity'),
    enabled: tab === 'report',
  });

  const { data: positions } = useQuery({
    queryKey: ['advisor', 'positions'],
    queryFn: () => getJson<{ positions?: Array<{ symbol: string; name: string; pnl: number }> }>('api/web/advisor/positions'),
    enabled: tab === 'report',
  });

  const { data: symbols = [] } = useQuery({
    queryKey: ['advisor', 'symbols'],
    queryFn: () => getJson<SymbolPnlRow[]>('api/web/advisor/symbols'),
    enabled: tab === 'report',
  });

  const { data: calendar = [] } = useQuery({
    queryKey: ['advisor', 'calendar', yr],
    queryFn: () => getJson<CalendarCell[]>(`api/web/advisor/calendar?scope=month&year=${yr}`),
    enabled: tab === 'report',
  });

  const eqOpt = useMemo<echarts.EChartsOption>(() => {
    const cc = chartColors(theme);
    const s = equity?.series || [];
    return {
      tooltip: { trigger: 'axis', backgroundColor: cc.tooltipBg, borderColor: cc.tooltipBorder, textStyle: { color: cc.tooltipText, fontSize: 12 } },
      legend: { data: ['总资产', '累计盈亏'], textStyle: { color: cc.text, fontSize: 11 } },
      grid: { left: 66, right: 20, top: 32, bottom: 26 },
      xAxis: { type: 'category', data: s.map((x) => x.day), axisLabel: { color: cc.text, fontSize: 10.5 }, axisLine: { lineStyle: { color: cc.axis } } },
      yAxis: { type: 'value', scale: true, axisLabel: { color: cc.text, fontSize: 10.5 }, splitLine: { lineStyle: { color: cc.grid } } },
      series: [
        { name: '总资产', type: 'line', smooth: true, showSymbol: false, lineStyle: { color: cc.info, width: 2 }, data: s.map((x) => x.total_asset) },
        { name: '累计盈亏', type: 'line', smooth: true, showSymbol: false, lineStyle: { color: cc.up, width: 1.6 }, data: s.map((x) => x.pnl_total) },
      ],
    };
  }, [equity, theme]);

  const logout = async () => {
    await postJson('api/auth/logout').catch(() => undefined);
    qc.clear();
    navigate('/login', { replace: true });
  };

  const agg = me?.aggregate || {};

  return (
    <div className="min-h-screen bg-[var(--bg)] text-[var(--ink)]">
      <header className="sticky top-0 z-20 h-[52px] px-4 bg-[var(--bg-elevated)] border-b border-[var(--border)] flex items-center gap-3">
        <div className="flex items-center gap-2">
          <div className="w-7 h-7 rounded-[7px] bg-[var(--surface-2)] border border-[var(--accent)]/45 flex items-center justify-center">
            <CandlestickChart className="w-4 h-4 text-[var(--accent)]" />
          </div>
          <span className="font-extrabold tracking-tight">QMT<span className="text-[var(--accent)]">-SMC</span></span>
        </div>
        <Badge tone="neutral"><EyeOff className="w-3 h-3" /> 投资顾问 · 脱敏只读</Badge>
        <div className="flex-1" />
        <span className="hidden sm:inline text-xs text-muted">{user.username}</span>
        <Button size="xs" variant="ghost" onClick={toggleTheme}>
          {theme === 'dark' ? <Sun className="w-3.5 h-3.5" /> : <Moon className="w-3.5 h-3.5" />}
        </Button>
        <Button size="xs" variant="ghost" onClick={() => void logout()}>
          <LogOut className="w-3.5 h-3.5" /> 退出
        </Button>
      </header>

      <main className="max-w-[1100px] mx-auto p-4 space-y-4">
        <div className="flex items-center justify-between gap-3 flex-wrap">
          <p className="text-xs text-muted">仅展示所辖客户的盈利汇总（客户以显示名脱敏，个股名称与买入成本已隐藏）。</p>
          <Segmented value={tab} onChange={setTab} size="xs" options={[{ value: 'home', label: '客户概览' }, { value: 'report', label: '聚合报表' }]} />
        </div>

        {tab === 'home' ? (
          <>
            <div className="grid grid-cols-2 lg:grid-cols-4 gap-3">
              <KpiCard label="客户总值" value={fmtMoney(agg.total_asset, false, 0)} />
              <KpiCard label="累计盈亏" value={fmtSigned(agg.pnl_total, false, 0)} valueClassName={pnlClass(agg.pnl_total)} />
              <KpiCard label="当日盈亏" value={fmtSigned(agg.pnl_day, false, 0)} valueClassName={pnlClass(agg.pnl_day)} />
              <KpiCard label="所辖客户" value={agg.client_count ?? 0} />
            </div>
            <Card title="客户盈利排行（按累计盈亏）" noPad>
              <div className="overflow-x-auto">
                <table className="term-table">
                  <thead><tr><th>客户</th><th className="text-right">总值</th><th className="text-right">累计盈亏</th><th className="text-right">当日盈亏</th></tr></thead>
                  <tbody>
                    {(me?.clients || []).map((c, i) => (
                      <tr key={i}>
                        <td className="font-medium">{c.display_name}</td>
                        <td className="text-right font-num">{fmtMoney(c.total_asset, false, 0)}</td>
                        <td className={cn('text-right font-num font-semibold', pnlClass(c.pnl_total))}>{fmtSigned(c.pnl_total, false, 0)}</td>
                        <td className={cn('text-right font-num', pnlClass(c.pnl_day))}>{fmtSigned(c.pnl_day, false, 0)}</td>
                      </tr>
                    ))}
                    {!(me?.clients?.length) && <tr><td colSpan={4}><EmptyState text="暂无分配的客户" /></td></tr>}
                  </tbody>
                </table>
              </div>
            </Card>
          </>
        ) : (
          <>
            <div className="grid grid-cols-2 sm:grid-cols-4 gap-3">
              <KpiCard label="总收益额" value={fmtSigned(summary?.total_return_amount, false, 0)} valueClassName={pnlClass(summary?.total_return_amount)} />
              <KpiCard label="总收益率" value={fmtPct(summary?.total_return_rate, true, 1)} valueClassName={pnlClass(summary?.total_return_rate)} />
              <KpiCard label="胜率" value={fmtPct(summary?.win_rate, false, 1)} />
              <KpiCard label="回合数" value={summary?.round_trips ?? 0} />
              <KpiCard label="夏普比率" value={summary?.sharpe == null ? '—' : Number(summary.sharpe).toFixed(2)} />
              <KpiCard label="最大回撤" value={fmtPct(summary?.max_drawdown, false, 1)} valueClassName="text-down" />
              <KpiCard label="最大单笔盈" value={fmtSigned(summary?.max_trade_gain, false, 0)} valueClassName="text-up" />
              <KpiCard label="最大单笔亏" value={fmtSigned(summary?.max_trade_loss, false, 0)} valueClassName="text-down" />
            </div>

            <Card title="聚合净值 / 累计盈亏曲线">
              {(equity?.series?.length || 0) > 0 ? <EChartBox height={300} option={eqOpt} /> : <EmptyState text="暂无净值数据" />}
            </Card>

            <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
              <Card title="当前持仓浮盈（脱敏）" noPad>
                <div className="overflow-x-auto">
                  <table className="term-table">
                    <thead><tr><th>股票（脱敏）</th><th className="text-right">浮动盈亏</th></tr></thead>
                    <tbody>
                      {(positions?.positions || []).map((p, i) => (
                        <tr key={i}>
                          <td>{p.name} <span className="font-num text-xs text-muted">{p.symbol}</span></td>
                          <td className={cn('text-right font-num font-semibold', pnlClass(p.pnl))}>{fmtSigned(p.pnl, false, 0)}</td>
                        </tr>
                      ))}
                      {!(positions?.positions?.length) && <tr><td colSpan={2}><EmptyState text="暂无持仓" /></td></tr>}
                    </tbody>
                  </table>
                </div>
              </Card>

              <Card title={`月度收益（${yr} 年）`} noPad>
                <div className="overflow-x-auto">
                  <table className="term-table">
                    <thead><tr><th>月份</th><th className="text-right">收益额</th><th className="text-right">收益率</th></tr></thead>
                    <tbody>
                      {calendar.map((c, i) => (
                        <tr key={i}>
                          <td className="font-num">{c.label || c.key}</td>
                          <td className={cn('text-right font-num font-semibold', pnlClass(c.pnl))}>{fmtSigned(c.pnl, false, 0)}</td>
                          <td className={cn('text-right font-num', pnlClass(c.rate))}>{fmtPct(c.rate, true, 1)}</td>
                        </tr>
                      ))}
                      {calendar.length === 0 && <tr><td colSpan={3}><EmptyState text="暂无月度数据" /></td></tr>}
                    </tbody>
                  </table>
                </div>
              </Card>
            </div>

            <Card title="个股历史盈亏（脱敏）" noPad>
              <div className="overflow-x-auto">
                <table className="term-table">
                  <thead><tr><th>股票</th><th className="text-right">回合</th><th className="text-right">胜率</th><th className="text-right">已实现</th><th className="text-right">浮盈</th><th className="text-right">合计</th></tr></thead>
                  <tbody>
                    {symbols.map((x, i) => (
                      <tr key={i}>
                        <td>{x.name} <span className="font-num text-xs text-muted">{x.symbol}</span></td>
                        <td className="text-right font-num">{x.round_trips}</td>
                        <td className="text-right font-num">{fmtPct(x.win_rate, false, 1)}</td>
                        <td className={cn('text-right font-num', pnlClass(x.realized_pnl))}>{fmtSigned(x.realized_pnl, false, 0)}</td>
                        <td className={cn('text-right font-num', pnlClass(x.unrealized_pnl))}>{x.unrealized_pnl == null ? '—' : fmtSigned(x.unrealized_pnl, false, 0)}</td>
                        <td className={cn('text-right font-num font-bold', pnlClass(x.total_pnl))}>{fmtSigned(x.total_pnl, false, 0)}</td>
                      </tr>
                    ))}
                    {symbols.length === 0 && <tr><td colSpan={6}><EmptyState text="暂无个股盈亏" /></td></tr>}
                  </tbody>
                </table>
              </div>
            </Card>
          </>
        )}
      </main>
    </div>
  );
};
