import React, { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { ArrowLeft, CandlestickChart, Play, RefreshCw, Trash2, Info } from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { boardOf, cn, fmtNum, fmtPct, fmtShortClock, fmtSigned, pnlClass } from '@/lib/format';
import type { ClientRow, DayTResponse } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Badge, Button, Card, ConfirmDialog, EmptyState, KpiCard, Segmented, Switch, SymbolLink } from '@/components/ui/Primitives';

export const DayTPage: React.FC = () => {
  const { openChart, signalrState } = useUiStore();
  const [clientId, setClientId] = useState('');
  const [kind, setKind] = useState<'' | 'high' | 'dip'>('');
  const [detailSym, setDetailSym] = useState<string | null>(null);
  const [autoRefresh, setAutoRefresh] = useState(false);
  const [showRules, setShowRules] = useState(false);
  const [simOpen, setSimOpen] = useState(false);
  const [clearOpen, setClearOpen] = useState(false);

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
  });

  const { data, isFetching, refetch } = useQuery({
    queryKey: ['dayt', clientId, kind],
    queryFn: () => {
      const p = new URLSearchParams();
      if (clientId) p.set('clientId', clientId);
      if (kind) p.set('kind', kind);
      return getJson<DayTResponse>(`api/web/dayt?${p.toString()}`);
    },
    refetchInterval: autoRefresh ? (signalrState === 'connected' ? 20_000 : 10_000) : false,
  });

  const s = data?.summary;
  const bySymbol = data?.by_symbol || [];
  const detailInfo = useMemo(() => bySymbol.find((x) => x.symbol === detailSym), [bySymbol, detailSym]);
  const detailRounds = useMemo(
    () => (data?.rounds || []).filter((r) => r.symbol === detailSym),
    [data, detailSym],
  );

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight flex items-center gap-2">
            <span>自动做T实验室</span>
            <button
              type="button"
              onClick={() => setShowRules((v) => !v)}
              className="inline-flex items-center gap-1 text-[11px] font-medium px-2 py-0.5 rounded-full bg-[var(--surface-2)] text-[var(--ink-muted)] hover:text-[var(--ink)] border border-[var(--border)] cursor-pointer"
            >
              <Info className="w-3 h-3" /> {showRules ? '隐藏规则' : '策略规则'}
            </button>
          </h2>
          <p className="text-xs text-[var(--ink-faint)]">统计近 1 年实盘与影子模拟做T回合（差价 = 卖出价 − 买回价，元/股）</p>
        </div>
        <div className="flex items-center gap-2">
          <Button size="sm" variant="primary" onClick={() => setSimOpen(true)}>
            <Play className="w-3.5 h-3.5" /> 模拟近 1 年
          </Button>
          <Button size="sm" variant="danger" onClick={() => setClearOpen(true)}>
            <Trash2 className="w-3.5 h-3.5" /> 清空记录
          </Button>
        </div>
      </div>

      {showRules && (
        <Card className="border-[var(--info-border)] bg-[var(--info-bg)]/40">
          <div className="grid grid-cols-1 md:grid-cols-3 gap-3 text-xs text-[var(--ink-muted)] leading-relaxed">
            <div>
              <div className="font-semibold text-[var(--ink)] mb-1">高抛（先卖后买）</div>
              3 根 K 线涨超阈值（默认 3%）且未涨停即卖；回落 1% 获利买回，或涨至卖价 +0.5 元止损买回（宁可小亏不卖飞）。
            </div>
            <div>
              <div className="font-semibold text-[var(--ink)] mb-1">低吸（先买后卖）</div>
              3 根 K 线跌超阈值（默认 5%）且未跌停、未破结构低即买；反弹 1% 卖出，收盘前未平按收盘价结算。
            </div>
            <div>
              <div className="font-semibold text-[var(--ink)] mb-1">影子模拟机制</div>
              未开启「自动做T」的股票也会照常回测记录，用于横向评估哪些标的适合开启实盘做T。每股每天全局仅一轮。
            </div>
          </div>
        </Card>
      )}

      <div className="grid grid-cols-2 lg:grid-cols-6 gap-3">
        <KpiCard label="做T个股" value={detailSym ? 1 : (s?.symbols ?? 0)} />
        <KpiCard label="完成回合" value={detailSym ? (detailInfo?.completed ?? 0) : (s?.completed ?? 0)} />
        <KpiCard label="成功次数" value={detailSym ? (detailInfo?.success ?? 0) : (s?.success ?? 0)} valueClassName="text-up" />
        <KpiCard label="未回补" value={detailSym ? (detailInfo?.open ?? 0) : (s?.open ?? 0)} />
        <KpiCard
          label="成功率"
          value={fmtPct(detailSym ? detailInfo?.success_rate : s?.success_rate, false, 1)}
        />
        <KpiCard
          label="累计差价 (元/股)"
          value={fmtSigned(detailSym ? detailInfo?.spread : s?.total_spread)}
          valueClassName={pnlClass(detailSym ? detailInfo?.spread : s?.total_spread)}
        />
      </div>

      <Card>
        <div className="flex items-center gap-2.5 flex-wrap">
          <select className="term-select min-w-[180px]" value={clientId} onChange={(e) => setClientId(e.target.value)}>
            <option value="">全部客户</option>
            {clients.map((c) => (
              <option key={c.client_id} value={c.client_id}>{c.name || c.account}</option>
            ))}
          </select>
          <Segmented
            value={kind}
            onChange={(v) => { setKind(v); setDetailSym(null); }}
            size="xs"
            options={[
              { value: '', label: '合并' },
              { value: 'high', label: '高抛 (先卖后买)' },
              { value: 'dip', label: '低吸 (先买后卖)' },
            ]}
          />
          <Button size="xs" variant="ghost" loading={isFetching} onClick={() => void refetch()}>
            <RefreshCw className="w-3.5 h-3.5" /> 刷新
          </Button>
          <Switch checked={autoRefresh} onChange={setAutoRefresh} label={<span className="text-xs text-[var(--ink-muted)]">自动刷新</span>} />
          {detailSym && (
            <div className="ml-auto flex items-center gap-2">
              <Button size="xs" variant="accent" onClick={() => openChart({ symbol: detailSym, name: detailInfo?.name || undefined, period: '15m' })}>
                <CandlestickChart className="w-3.5 h-3.5" /> 15m/分时图
              </Button>
              <Button size="xs" variant="ghost" onClick={() => setDetailSym(null)}>
                <ArrowLeft className="w-3.5 h-3.5" /> 返回汇总
              </Button>
            </div>
          )}
        </div>
      </Card>

      {!detailSym ? (
        <Card title={`按股票汇总 (${bySymbol.length} 只 · 点击行看逐轮明细)`} noPad>
          <div className="overflow-x-auto">
            <table className="term-table">
              <thead>
                <tr>
                  <th>标的</th>
                  <th>板块</th>
                  <th className="text-right">完成回合</th>
                  <th className="text-right">成功</th>
                  <th className="text-right">未回补</th>
                  <th className="text-right">成功率</th>
                  <th className="text-right">累计差价 (元/股)</th>
                </tr>
              </thead>
              <tbody>
                {bySymbol.map((r) => (
                  <tr key={r.symbol} className="cursor-pointer" onClick={() => setDetailSym(r.symbol)}>
                    <td>
                      <SymbolLink symbol={r.symbol} name={r.name} period="15m" />
                    </td>
                    <td className="text-xs text-[var(--ink-faint)]">{boardOf(r.symbol)}</td>
                    <td className="text-right font-num">{r.completed}</td>
                    <td className="text-right font-num text-up font-semibold">{r.success}</td>
                    <td className={cn('text-right font-num', r.open ? 'text-warn' : 'text-faint')}>{r.open}</td>
                    <td className="text-right font-num">{fmtPct(r.success_rate, false, 1)}</td>
                    <td className={cn('text-right font-num font-bold', pnlClass(r.spread))}>{fmtSigned(r.spread)}</td>
                  </tr>
                ))}
                {bySymbol.length === 0 && (
                  <tr>
                    <td colSpan={7}>
                      <EmptyState text="近 1 年暂无做T记录" sub="可点击右上角「模拟近 1 年」触发影子回测" />
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        </Card>
      ) : (
        <Card title={`${detailSym} ${detailInfo?.name || ''} · 逐轮明细 (${detailRounds.length})`} noPad>
          <div className="overflow-x-auto">
            <table className="term-table">
              <thead>
                <tr>
                  <th>日期</th>
                  <th>方向</th>
                  <th>卖出时间</th>
                  <th className="text-right">卖出价</th>
                  <th>买回时间</th>
                  <th className="text-right">买回价</th>
                  <th className="text-right">数量</th>
                  <th className="text-right">差价 (元/股)</th>
                  <th>结果</th>
                  <th>类型</th>
                </tr>
              </thead>
              <tbody>
                {detailRounds.map((r, i) => {
                  const open = r.status === 'open';
                  return (
                    <tr key={i}>
                      <td className="font-num text-xs">{r.date || '—'}</td>
                      <td>
                        <Badge tone={r.kind === 'dip' ? 'up' : 'info'}>{r.kind === 'dip' ? '低吸' : '高抛'}</Badge>
                      </td>
                      <td className="font-num text-xs text-[var(--ink-muted)]">{fmtShortClock(r.sell_time)}</td>
                      <td className="text-right font-num text-down">{fmtNum(r.sell_price)}</td>
                      <td className="font-num text-xs text-[var(--ink-muted)]">{open ? '—' : fmtShortClock(r.buy_time)}</td>
                      <td className={cn('text-right font-num', open ? 'text-faint' : 'text-up')}>
                        {open ? '—' : fmtNum(r.buy_price)}
                      </td>
                      <td className="text-right font-num">{r.qty ?? 0}</td>
                      <td className={cn('text-right font-num font-semibold', open ? 'text-faint' : pnlClass(r.spread))}>
                        {open ? '—' : fmtSigned(r.spread)}
                      </td>
                      <td>
                        <Badge tone={open ? 'warn' : r.success ? 'up' : 'down'}>
                          {open ? '未回补' : r.success ? '成功' : '亏损'}
                        </Badge>
                      </td>
                      <td>
                        <Badge tone={r.executed ? 'accent' : 'neutral'}>{r.executed ? '实盘' : '模拟'}</Badge>
                      </td>
                    </tr>
                  );
                })}
                {detailRounds.length === 0 && (
                  <tr>
                    <td colSpan={10}>
                      <EmptyState text="无回合明细" />
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        </Card>
      )}

      <ConfirmDialog
        open={simOpen}
        onClose={() => setSimOpen(false)}
        onConfirm={async () => {
          const r = await postJson<{ ok: boolean; clients?: number; msg?: string }>(
            'api/web/dayt/simulate',
            clientId ? { clientId } : {},
          );
          if (r.ok) toast.success(`已下发模拟到 ${r.clients ?? 0} 个在线客户端，数十秒后刷新查看`);
          else toast.error(r.msg || '无在线客户端');
          setSimOpen(false);
        }}
        tone="primary"
        title="触发近 1 年做T影子模拟"
        description={`将向${clientId ? '所选' : '全部在线'}客户端下发 1 年期历史回放任务，期间客户端可能短暂繁忙。是否继续？`}
        confirmLabel="下发模拟"
      />

      <ConfirmDialog
        open={clearOpen}
        onClose={() => setClearOpen(false)}
        onConfirm={async () => {
          const body: Record<string, string> = {};
          if (clientId) body.clientId = clientId;
          if (kind) body.kind = kind;
          const r = await postJson<{ deleted?: number }>('api/web/dayt/clear', body);
          toast.success(`已清空 ${r.deleted ?? 0} 条做T记录`);
          void refetch();
          setClearOpen(false);
        }}
        title="危险操作：清空做T记录"
        description="确认清空当前筛选范围的做T记录？此操作不可撤销。"
        confirmLabel="确认清空"
      />
    </div>
  );
};
