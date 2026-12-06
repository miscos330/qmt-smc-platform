import React, { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Search, Download, Trash2, GitCompareArrows, AlertTriangle, CheckCircle2, Gauge } from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { exportCsv, fmtNum, fmtTime, noteCn, orderStatusCn, originCn } from '@/lib/format';
import type { ClientRow, OrderRow } from '@/lib/types';
import { Badge, Button, Card, ConfirmDialog, EmptyState, KpiCard, Segmented, SymbolLink } from '@/components/ui/Primitives';

interface OrderLite {
  clientId: string;
  clientName: string;
  symbol: string;
  name: string;
  side: string;
  origin: string;
  price: number;
  volume: number;
  fee: number;
  orderTime: number;
  status: string;
  note: string;
}

interface MatchedPair {
  clientName: string;
  symbol: string;
  name: string;
  side: string;
  intentTime: number;
  fillTime: number;
  latencyMs: number;
  intentPrice: number;
  fillPrice: number;
  intentQty: number;
  fillQty: number;
  slippageBps: number;
  slippageYuan: number;
  fee: number;
  status: string;
}

interface ReconcileReport {
  intentCount: number;
  brokerCount: number;
  matchedCount: number;
  unmatchedIntents: number;
  orphanBrokerFills: number;
  matchRate: number;
  avgSlippageBps: number;
  totalSlippageYuan: number;
  totalFee: number;
  totalNotional: number;
  pairs: MatchedPair[];
  missingIntents: OrderLite[];
  orphanFills: OrderLite[];
}

export const OrdersPage: React.FC = () => {
  const [tab, setTab] = useState<'list' | 'reconcile'>('list');
  const [clientId, setClientId] = useState('');
  const [source, setSource] = useState<'strategy' | 'broker' | 'all'>('strategy');
  const [windowMin, setWindowMin] = useState(10);
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [symbol, setSymbol] = useState('');
  const [clearOpen, setClearOpen] = useState(false);
  const [clearing, setClearing] = useState(false);

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
  });

  const queryStr = useMemo(() => {
    const p = new URLSearchParams();
    if (clientId) p.set('clientId', clientId);
    p.set('source', source);
    if (from) p.set('from', String(new Date(`${from}T00:00:00`).getTime()));
    if (to) p.set('to', String(new Date(`${to}T23:59:59`).getTime()));
    if (symbol.trim()) p.set('symbol', symbol.trim().toUpperCase());
    return p.toString();
  }, [clientId, source, from, to, symbol]);

  const { data: rows = [], isFetching, refetch } = useQuery({
    queryKey: ['orders', queryStr],
    queryFn: () => getJson<OrderRow[]>(`api/web/orders/search?${queryStr}`),
    enabled: tab === 'list',
  });

  const recQueryStr = useMemo(() => {
    const p = new URLSearchParams();
    if (clientId) p.set('clientId', clientId);
    if (from) p.set('from', String(new Date(`${from}T00:00:00`).getTime()));
    if (to) p.set('to', String(new Date(`${to}T23:59:59`).getTime()));
    if (symbol.trim()) p.set('symbol', symbol.trim().toUpperCase());
    p.set('windowMin', String(windowMin));
    return p.toString();
  }, [clientId, from, to, symbol, windowMin]);

  const { data: recRes, isFetching: recFetching, refetch: recRefetch } = useQuery({
    queryKey: ['orders-reconcile', recQueryStr],
    queryFn: () => getJson<{ ok: boolean; report: ReconcileReport }>(`api/web/orders/reconcile?${recQueryStr}`),
    enabled: tab === 'reconcile',
  });
  const report = recRes?.report;

  const summary = useMemo(() => {
    let buyCnt = 0;
    let sellCnt = 0;
    let totalFee = 0;
    let notional = 0;
    for (const r of rows) {
      if (r.side === 'buy') buyCnt++;
      else sellCnt++;
      totalFee += Number(r.fee ?? 0);
      notional += Number(r.price ?? 0) * Number(r.volume ?? 0);
    }
    return { buyCnt, sellCnt, totalFee, notional };
  }, [rows]);

  const handleClear = async () => {
    setClearing(true);
    try {
      const p = new URLSearchParams({ source });
      if (clientId) p.set('clientId', clientId);
      const r = await postJson<{ ok: boolean; deleted?: number; msg?: string }>(`api/web/orders/clear?${p.toString()}`);
      if (r.ok) {
        toast.success(`已清空 ${r.deleted ?? 0} 条记录`);
        void refetch();
      } else toast.error(r.msg || '清空失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '清空失败');
    } finally {
      setClearing(false);
      setClearOpen(false);
    }
  };

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">买卖成交对账</h2>
          <p className="text-xs text-[var(--ink-faint)]">区分“策略操作意图”与“券商真实成交回报（含手续费）”</p>
        </div>
        <div className="flex items-center gap-2 flex-wrap">
          <Segmented
            value={tab}
            onChange={setTab}
            options={[
              { value: 'list', label: '委托/成交明细' },
              { value: 'reconcile', label: '三方对账 & 滑点归因' },
            ]}
          />
          {tab === 'list' && (
            <>
              <Button
                size="sm"
                variant="ghost"
                onClick={() =>
                  exportCsv(
                    `orders_${source}_${new Date().toISOString().slice(0, 10)}.csv`,
                    ['时间', '客户', '代码', '名称', '方向', '来源', '价格', '数量', '状态', '手续费', '动机'],
                    rows.map((o) => [
                      fmtTime(o.order_time),
                      o.client_name || '',
                      o.symbol,
                      o.stock_name || o.name || '',
                      o.side === 'buy' ? '买入' : '卖出',
                      originCn(o.origin),
                      o.price ?? '',
                      o.volume ?? 0,
                      o.status ?? '',
                      o.fee ?? 0,
                      noteCn(o.note),
                    ]),
                  )
                }
              >
                <Download className="w-3.5 h-3.5" /> 导出 CSV
              </Button>
              <Button size="sm" variant="danger" onClick={() => setClearOpen(true)}>
                <Trash2 className="w-3.5 h-3.5" /> 清空记录
              </Button>
            </>
          )}
        </div>
      </div>

      <Card>
        <div className="flex items-center gap-2.5 flex-wrap">
          {tab === 'list' ? (
            <Segmented
              value={source}
              onChange={setSource}
              options={[
                { value: 'strategy', label: '策略操作' },
                { value: 'broker', label: '券商成交' },
                { value: 'all', label: '全部' },
              ]}
            />
          ) : (
            <select
              className="term-select text-xs"
              value={windowMin}
              onChange={(e) => setWindowMin(Number(e.target.value))}
            >
              <option value={5}>时间窗：±5 分钟</option>
              <option value={10}>时间窗：±10 分钟</option>
              <option value={30}>时间窗：±30 分钟</option>
              <option value={60}>时间窗：±60 分钟</option>
            </select>
          )}
          <select className="term-select min-w-[180px]" value={clientId} onChange={(e) => setClientId(e.target.value)}>
            <option value="">全部客户</option>
            {clients.map((c) => (
              <option key={c.client_id} value={c.client_id}>{c.name || c.account} ({c.account})</option>
            ))}
          </select>
          <input type="date" className="term-input font-num" value={from} onChange={(e) => setFrom(e.target.value)} />
          <span className="text-xs text-[var(--ink-faint)]">至</span>
          <input type="date" className="term-input font-num" value={to} onChange={(e) => setTo(e.target.value)} />
          <input
            className="term-input font-num w-32"
            placeholder="代码筛选"
            value={symbol}
            onChange={(e) => setSymbol(e.target.value)}
            onKeyDown={(e) => e.key === 'Enter' && void refetch()}
          />
          <Button
            variant="primary"
            size="sm"
            loading={tab === 'list' ? isFetching : recFetching}
            onClick={() => void (tab === 'list' ? refetch() : recRefetch())}
          >
            <Search className="w-3.5 h-3.5" /> {tab === 'list' ? '查询' : '立即对账'}
          </Button>
          {tab === 'list' ? (
            <div className="ml-auto flex items-center gap-3 text-xs font-num text-[var(--ink-muted)]">
              <span>共 <b className="text-[var(--ink)]">{rows.length}</b> 笔</span>
              <span className="text-up">买 {summary.buyCnt}</span>
              <span className="text-down">卖 {summary.sellCnt}</span>
              <span>费用 {fmtNum(summary.totalFee)}</span>
            </div>
          ) : (
            <div className="ml-auto flex items-center gap-3 text-xs font-num text-[var(--ink-muted)]">
              <span>意图 <b className="text-[var(--ink)]">{report?.intentCount ?? 0}</b></span>
              <span>券商回报 <b className="text-[var(--ink)]">{report?.brokerCount ?? 0}</b></span>
              <span>已匹配 <b className="text-[var(--accent)]">{report?.matchedCount ?? 0}</b></span>
            </div>
          )}
        </div>
      </Card>

      {tab === 'list' ? (
      <Card noPad>
        <div className="overflow-x-auto max-h-[65vh]">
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
                <th className="text-right">手续费</th>
                <th>策略动机</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((o, i) => {
                const st = orderStatusCn(o.status);
                return (
                  <tr key={o.id || i}>
                    <td className="font-num text-xs text-[var(--ink-muted)] whitespace-nowrap">{fmtTime(o.order_time)}</td>
                    <td className="text-xs">{o.client_name || ''}</td>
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
                    <td className="text-right font-num text-[var(--ink-muted)]">{fmtNum(o.fee)}</td>
                    <td className="text-xs text-[var(--ink-muted)]">{noteCn(o.note)}</td>
                  </tr>
                );
              })}
              {rows.length === 0 && (
                <tr>
                  <td colSpan={10}>
                    <EmptyState text="无匹配的买卖记录" />
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </Card>
      ) : (
        <div className="space-y-4">
          <div className="grid grid-cols-2 md:grid-cols-3 lg:grid-cols-6 gap-3">
            <KpiCard
              label="成交匹配率"
              value={`${((report?.matchRate ?? 0) * 100).toFixed(1)}%`}
              sub={`${report?.matchedCount ?? 0} / ${report?.intentCount ?? 0} 意图单`}
              valueClassName="text-[var(--accent)]"
              icon={<CheckCircle2 className="w-4 h-4" />}
            />
            <KpiCard
              label="平均滑点 (bps)"
              value={`${(report?.avgSlippageBps ?? 0) >= 0 ? '+' : ''}${(report?.avgSlippageBps ?? 0).toFixed(2)}`}
              sub="正值为不利滑点"
              valueClassName={(report?.avgSlippageBps ?? 0) > 5 ? 'text-up' : 'text-down'}
              icon={<Gauge className="w-4 h-4" />}
            />
            <KpiCard
              label="滑点成本 (元)"
              value={fmtNum(report?.totalSlippageYuan ?? 0)}
              sub={`名义成交 ${fmtNum(report?.totalNotional ?? 0)}`}
              valueClassName={(report?.totalSlippageYuan ?? 0) > 0 ? 'text-up' : 'text-down'}
            />
            <KpiCard label="累计手续费" value={fmtNum(report?.totalFee ?? 0)} sub="券商实收佣金/税费" />
            <KpiCard
              label="漏单 (未匹配意图)"
              value={report?.unmatchedIntents ?? 0}
              sub="有信号意图无成交"
              valueClassName={(report?.unmatchedIntents ?? 0) > 0 ? 'text-up' : 'text-[var(--ink)]'}
              icon={<AlertTriangle className="w-4 h-4" />}
            />
            <KpiCard
              label="幽灵成交 (孤立回报)"
              value={report?.orphanBrokerFills ?? 0}
              sub="手动/外部或超窗成交"
              valueClassName={(report?.orphanBrokerFills ?? 0) > 0 ? 'text-[var(--warn)]' : 'text-[var(--ink)]'}
              icon={<GitCompareArrows className="w-4 h-4" />}
            />
          </div>

          <Card title="已匹配对账明细与滑点归因" subtitle="按 (client_id, symbol, side) 在时间窗内贪心匹配；正 bps 表示买贵/卖低" noPad>
            <div className="overflow-x-auto max-h-[42vh]">
              <table className="term-table">
                <thead>
                  <tr>
                    <th>意图时间</th>
                    <th>客户</th>
                    <th>标的</th>
                    <th>方向</th>
                    <th className="text-right">意图价</th>
                    <th className="text-right">成交价</th>
                    <th className="text-right">意图/成交量</th>
                    <th className="text-right">延迟 (ms)</th>
                    <th className="text-right">滑点 (bps)</th>
                    <th className="text-right">滑点 (元)</th>
                    <th className="text-right">费用</th>
                    <th>对账状态</th>
                  </tr>
                </thead>
                <tbody>
                  {(report?.pairs ?? []).map((p, idx) => (
                    <tr key={`${p.symbol}-${p.intentTime}-${idx}`}>
                      <td className="font-num text-xs text-[var(--ink-muted)] whitespace-nowrap">{fmtTime(p.intentTime)}</td>
                      <td className="text-xs">{p.clientName}</td>
                      <td><SymbolLink symbol={p.symbol} name={p.name} /></td>
                      <td><Badge tone={p.side === 'buy' ? 'up' : 'down'}>{p.side === 'buy' ? '买入' : '卖出'}</Badge></td>
                      <td className="text-right font-num">{fmtNum(p.intentPrice)}</td>
                      <td className="text-right font-num">{fmtNum(p.fillPrice)}</td>
                      <td className="text-right font-num">{p.intentQty} / {p.fillQty}</td>
                      <td className="text-right font-num text-xs text-[var(--ink-muted)]">{p.latencyMs}</td>
                      <td className={`text-right font-num font-semibold ${p.slippageBps > 0 ? 'text-up' : 'text-down'}`}>
                        {p.slippageBps >= 0 ? '+' : ''}{p.slippageBps.toFixed(2)}
                      </td>
                      <td className={`text-right font-num ${p.slippageYuan > 0 ? 'text-up' : 'text-down'}`}>
                        {fmtNum(p.slippageYuan)}
                      </td>
                      <td className="text-right font-num text-[var(--ink-muted)]">{fmtNum(p.fee)}</td>
                      <td>
                        <Badge tone={p.status === 'matched' ? 'down' : 'warn'}>
                          {p.status === 'matched' ? '完全匹配' : '数量差异'}
                        </Badge>
                      </td>
                    </tr>
                  ))}
                  {(report?.pairs?.length ?? 0) === 0 && (
                    <tr><td colSpan={12}><EmptyState text="当前筛选区间无已匹配成交对" /></td></tr>
                  )}
                </tbody>
              </table>
            </div>
          </Card>

          <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
            <Card title={`未匹配策略意图 / 漏单 (${report?.missingIntents?.length ?? 0})`} noPad>
              <div className="overflow-x-auto max-h-[28vh]">
                <table className="term-table">
                  <thead>
                    <tr><th>时间</th><th>客户</th><th>标的</th><th>方向</th><th className="text-right">价格</th><th className="text-right">数量</th></tr>
                  </thead>
                  <tbody>
                    {(report?.missingIntents ?? []).map((x, i) => (
                      <tr key={`m-${i}`}>
                        <td className="font-num text-xs text-[var(--ink-muted)]">{fmtTime(x.orderTime)}</td>
                        <td className="text-xs">{x.clientName}</td>
                        <td><SymbolLink symbol={x.symbol} name={x.name} clientId={x.clientId} /></td>
                        <td><Badge tone={x.side === 'buy' ? 'up' : 'down'}>{x.side === 'buy' ? '买' : '卖'}</Badge></td>
                        <td className="text-right font-num">{fmtNum(x.price)}</td>
                        <td className="text-right font-num">{x.volume}</td>
                      </tr>
                    ))}
                    {(report?.missingIntents?.length ?? 0) === 0 && (
                      <tr><td colSpan={6}><EmptyState text="无漏单记录" /></td></tr>
                    )}
                  </tbody>
                </table>
              </div>
            </Card>
            <Card title={`未匹配券商成交 / 幽灵单 (${report?.orphanFills?.length ?? 0})`} noPad>
              <div className="overflow-x-auto max-h-[28vh]">
                <table className="term-table">
                  <thead>
                    <tr><th>时间</th><th>客户</th><th>标的</th><th>方向</th><th className="text-right">价格</th><th className="text-right">数量</th></tr>
                  </thead>
                  <tbody>
                    {(report?.orphanFills ?? []).map((x, i) => (
                      <tr key={`o-${i}`}>
                        <td className="font-num text-xs text-[var(--ink-muted)]">{fmtTime(x.orderTime)}</td>
                        <td className="text-xs">{x.clientName}</td>
                        <td><SymbolLink symbol={x.symbol} name={x.name} clientId={x.clientId} /></td>
                        <td><Badge tone={x.side === 'buy' ? 'up' : 'down'}>{x.side === 'buy' ? '买' : '卖'}</Badge></td>
                        <td className="text-right font-num">{fmtNum(x.price)}</td>
                        <td className="text-right font-num">{x.volume}</td>
                      </tr>
                    ))}
                    {(report?.orphanFills?.length ?? 0) === 0 && (
                      <tr><td colSpan={6}><EmptyState text="无幽灵成交记录" /></td></tr>
                    )}
                  </tbody>
                </table>
              </div>
            </Card>
          </div>
        </div>
      )}

      <ConfirmDialog
        open={clearOpen}
        onClose={() => setClearOpen(false)}
        onConfirm={handleClear}
        loading={clearing}
        tone="danger"
        title="危险操作：清空买卖记录"
        description={`确认清空【${source === 'broker' ? '券商成交' : source === 'strategy' ? '策略操作' : '全部'} · ${clientId ? '指定客户' : '全部客户'}】的买卖记录？此操作不可撤销。`}
        confirmLabel="确认永久清空"
      />
    </div>
  );
};
