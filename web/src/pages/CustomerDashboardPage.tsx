import React, { useEffect, useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Bell, CandlestickChart, LogOut, Moon, Sun } from 'lucide-react';
import type * as echarts from 'echarts';
import { getJson, postJson } from '@/lib/http';
import { cn, fmtMoney, fmtNum, fmtPct, fmtSigned, fmtTime, orderStatusCn, pnlClass, truthy } from '@/lib/format';
import { computeExtendedStats } from '@/lib/metrics';
import type { AnnouncementRow, AuthMe, ClientRow, EquityPoint, OrderRow, PositionRow, ReportSummary } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Badge, Button, Card, EmptyState, KpiCard, Modal, Segmented, SymbolLink } from '@/components/ui/Primitives';
import { EChartBox, chartColors } from '@/components/ui/EChartBox';
import { SymbolChartDrawer } from '@/components/chart/SymbolChartDrawer';

function dayKey(ms: number): string {
  const d = new Date(Number(ms));
  const z = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${z(d.getMonth() + 1)}-${z(d.getDate())}`;
}

export const CustomerDashboardPage: React.FC<{ user: AuthMe }> = ({ user }) => {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const { theme, toggleTheme, signalrState } = useUiStore();
  const [months, setMonths] = useState<'1' | '3' | '6' | '12' | '0'>('1');
  const [annOpen, setAnnOpen] = useState(false);
  const [popupShown, setPopupShown] = useState(false);

  const poll = signalrState === 'connected' ? 30_000 : 5_000;

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
    refetchInterval: poll,
  });
  const me = clients[0];
  const cid = me?.client_id || '';

  const { data: positions = [] } = useQuery({
    queryKey: ['positions', cid],
    queryFn: () => getJson<PositionRow[]>(`api/web/positions?clientId=${encodeURIComponent(cid)}`),
    enabled: Boolean(cid),
    refetchInterval: poll,
  });

  const { data: orders = [] } = useQuery({
    queryKey: ['orders', cid],
    queryFn: () => getJson<OrderRow[]>(`api/web/orders?clientId=${encodeURIComponent(cid)}&limit=1000`),
    enabled: Boolean(cid),
    refetchInterval: poll,
  });

  const { data: summary } = useQuery({
    queryKey: ['report-summary', cid],
    queryFn: () => getJson<ReportSummary>(`api/web/report/summary?clientId=${encodeURIComponent(cid)}`),
    enabled: Boolean(cid),
    refetchInterval: poll,
  });

  const { data: equity = [] } = useQuery({
    queryKey: ['equity', cid, months],
    queryFn: () => {
      const p = new URLSearchParams({ clientId: cid });
      const m = Number(months);
      if (m > 0) {
        const d = new Date();
        d.setMonth(d.getMonth() - m);
        p.set('from', String(d.getTime()));
      }
      return getJson<EquityPoint[]>(`api/web/equity?${p.toString()}`);
    },
    enabled: Boolean(cid),
    refetchInterval: 30_000,
  });

  const { data: anns = [] } = useQuery({
    queryKey: ['announcements'],
    queryFn: () => getJson<AnnouncementRow[]>('api/web/announcements'),
  });

  useEffect(() => {
    if (!popupShown && anns.some((a) => truthy(a.popup))) {
      setAnnOpen(true);
      setPopupShown(true);
    }
  }, [anns, popupShown]);

  const ext = useMemo(() => computeExtendedStats(equity), [equity]);

  const chartOpt = useMemo<echarts.EChartsOption>(() => {
    const cc = chartColors(theme);
    const byDay = new Map<string, number>();
    for (const r of equity) byDay.set(dayKey(r.bar_time), Number(r.total_asset));
    const days = Array.from(byDay.keys()).sort();
    const navs = days.map((d) => byDay.get(d)!);
    const idx = new Map<string, number>(days.map((d, i) => [d, i]));
    const buys: Array<{ value: [number, number] }> = [];
    const sells: Array<{ value: [number, number] }> = [];
    for (const o of orders) {
      const dk = dayKey(o.order_time);
      const x = idx.get(dk);
      if (x === undefined) continue;
      const pt = { value: [x, byDay.get(dk)!] as [number, number] };
      if (o.side === 'buy') buys.push(pt);
      else sells.push(pt);
    }
    return {
      tooltip: { trigger: 'axis', backgroundColor: cc.tooltipBg, borderColor: cc.tooltipBorder, textStyle: { color: cc.tooltipText, fontSize: 12 } },
      grid: { left: 68, right: 18, top: 18, bottom: 26 },
      xAxis: { type: 'category', boundaryGap: false, data: days, axisLabel: { color: cc.text, fontSize: 10.5 }, axisLine: { lineStyle: { color: cc.axis } } },
      yAxis: { type: 'value', scale: true, axisLabel: { color: cc.text, fontSize: 10.5 }, splitLine: { lineStyle: { color: cc.grid } } },
      series: [
        {
          name: '净值',
          type: 'line',
          showSymbol: false,
          smooth: true,
          lineStyle: { color: cc.info, width: 2 },
          areaStyle: { color: `${cc.info}26` },
          data: navs,
        },
        { name: '买入', type: 'scatter', symbol: 'triangle', symbolSize: 9, itemStyle: { color: cc.up }, data: buys },
        { name: '卖出', type: 'scatter', symbol: 'triangle', symbolRotate: 180, symbolSize: 9, itemStyle: { color: cc.down }, data: sells },
      ],
    };
  }, [equity, orders, theme]);

  const logout = async () => {
    await postJson('api/auth/logout').catch(() => undefined);
    qc.clear();
    navigate('/login', { replace: true });
  };

  const dayRate = me && me.total_asset && me.pnl_day != null && me.total_asset - me.pnl_day > 0 ? me.pnl_day / (me.total_asset - me.pnl_day) : null;
  const totRate = me && me.total_asset && me.pnl_total != null && me.total_asset - me.pnl_total > 0 ? me.pnl_total / (me.total_asset - me.pnl_total) : null;

  return (
    <div className="min-h-screen bg-[var(--bg)] text-[var(--ink)]">
      <header className="sticky top-0 z-20 h-[52px] px-4 bg-[var(--bg-elevated)] border-b border-[var(--border)] flex items-center gap-3">
        <div className="flex items-center gap-2">
          <div className="w-7 h-7 rounded-[7px] bg-[var(--surface-2)] border border-[var(--accent)]/45 flex items-center justify-center">
            <CandlestickChart className="w-4 h-4 text-[var(--accent)]" />
          </div>
          <span className="font-extrabold tracking-tight">QMT<span className="text-[var(--accent)]">-SMC</span></span>
        </div>
        <span className="text-xs text-muted border-l border-[var(--border)] pl-3 truncate">{me?.name || me?.account || '我的账户'}</span>
        <div className="flex-1" />
        <span className="hidden sm:inline font-num text-xs text-muted">{user.account || user.username}</span>
        <Button size="xs" variant="ghost" onClick={() => setAnnOpen(true)}>
          <Bell className="w-3.5 h-3.5" /> 公告{anns.length > 0 ? ` (${anns.length})` : ''}
        </Button>
        <Button size="xs" variant="ghost" onClick={toggleTheme} aria-label="切换主题">
          {theme === 'dark' ? <Sun className="w-3.5 h-3.5" /> : <Moon className="w-3.5 h-3.5" />}
        </Button>
        <Button size="xs" variant="ghost" onClick={() => void logout()}>
          <LogOut className="w-3.5 h-3.5" /> 退出
        </Button>
      </header>

      <main className="max-w-[1160px] mx-auto p-4 space-y-4">
        <div className="grid grid-cols-2 lg:grid-cols-4 gap-3">
          <KpiCard label="总资产" value={fmtMoney(me?.total_asset)} />
          <KpiCard label="可用资金" value={fmtMoney(me?.available)} />
          <KpiCard label="当日盈亏" value={fmtSigned(me?.pnl_day)} sub={dayRate != null ? fmtPct(dayRate, true) : undefined} valueClassName={pnlClass(me?.pnl_day)} />
          <KpiCard label="累计盈亏" value={fmtSigned(me?.pnl_total)} sub={totRate != null ? fmtPct(totRate, true) : undefined} valueClassName={pnlClass(me?.pnl_total)} />
        </div>

        <div className="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-6 gap-3">
          <KpiCard label="投资胜率" value={fmtPct(summary?.win_rate)} />
          <KpiCard label="平均收益率" value={fmtPct(summary?.avg_return_rate, true)} valueClassName={pnlClass(summary?.avg_return_rate)} />
          <KpiCard label="回合数" value={summary?.round_trips ?? 0} />
          <KpiCard label="最大回撤" value={summary?.max_drawdown != null ? fmtPct(summary.max_drawdown) : `${ext.maxDrawdownPct}%`} valueClassName="text-down" />
          <KpiCard label="成交笔数" value={summary?.trade_count ?? 0} />
          <KpiCard label="累计手续费" value={fmtMoney(summary?.total_fee)} />
        </div>

        <Card
          title="净值曲线（含买卖点标记）"
          actions={
            <Segmented
              value={months}
              onChange={setMonths}
              size="xs"
              options={[
                { value: '1', label: '1月' },
                { value: '3', label: '3月' },
                { value: '6', label: '6月' },
                { value: '12', label: '1年' },
                { value: '0', label: '全部' },
              ]}
            />
          }
        >
          {equity.length > 0 ? <EChartBox height={310} option={chartOpt} /> : <EmptyState text="暂无净值数据" />}
        </Card>

        <Card title={`当前持仓 (${positions.length})`} noPad>
          <div className="overflow-x-auto">
            <table className="term-table">
              <thead><tr><th>标的</th><th className="text-right">数量</th><th className="text-right">市值</th><th className="text-right">浮盈</th><th className="text-right">盈亏%</th></tr></thead>
              <tbody>
                {positions.map((p, i) => (
                  <tr key={i}>
                    <td><SymbolLink symbol={p.symbol} name={p.name} /></td>
                    <td className="text-right font-num">{p.volume}</td>
                    <td className="text-right font-num">{fmtMoney(p.market_value)}</td>
                    <td className={cn('text-right font-num font-semibold', pnlClass(p.pnl))}>{fmtSigned(p.pnl)}</td>
                    <td className={cn('text-right font-num font-semibold', pnlClass(p.pnl_pct))}>{fmtPct(p.pnl_pct, true)}</td>
                  </tr>
                ))}
                {positions.length === 0 && <tr><td colSpan={5}><EmptyState text="当前无持仓" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>

        <Card title={`历史成交 (最近 ${Math.min(orders.length, 200)} 笔)`} noPad>
          <div className="overflow-x-auto max-h-[420px]">
            <table className="term-table">
              <thead><tr><th>时间</th><th>代码</th><th>方向</th><th className="text-right">价格</th><th className="text-right">数量</th><th>状态</th></tr></thead>
              <tbody>
                {orders.slice(0, 200).map((o, i) => {
                  const st = orderStatusCn(o.status);
                  return (
                    <tr key={i}>
                      <td className="font-num text-xs text-muted">{fmtTime(o.order_time)}</td>
                      <td className="font-num">{o.symbol}</td>
                      <td><Badge tone={o.side === 'buy' ? 'up' : 'down'}>{o.side === 'buy' ? '买' : '卖'}</Badge></td>
                      <td className="text-right font-num">{fmtNum(o.price)}</td>
                      <td className="text-right font-num">{o.volume ?? 0}</td>
                      <td><Badge tone={st.tone === 'muted' ? 'neutral' : st.tone}>{st.label}</Badge></td>
                    </tr>
                  );
                })}
                {orders.length === 0 && <tr><td colSpan={6}><EmptyState text="暂无历史成交" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>
      </main>

      <Modal open={annOpen} onClose={() => setAnnOpen(false)} title="系统公告" footer={<Button variant="accent" onClick={() => setAnnOpen(false)}>我知道了</Button>}>
        {anns.length === 0 ? (
          <EmptyState text="暂无公告" />
        ) : (
          <div className="divide-y divide-[var(--border)]">
            {anns.map((a) => (
              <div key={a.id} className="py-3 first:pt-0 last:pb-0">
                <div className="font-bold text-sm">{a.title}</div>
                <div className="text-xs text-muted whitespace-pre-wrap mt-1 leading-relaxed">{a.content}</div>
              </div>
            ))}
          </div>
        )}
      </Modal>
      <SymbolChartDrawer />
    </div>
  );
};
