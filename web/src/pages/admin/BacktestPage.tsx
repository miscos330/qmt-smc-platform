import React, { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Play, CandlestickChart, RefreshCw, Eye } from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { cn, fmtNum, fmtSigTime, fmtTime, pnlClass } from '@/lib/format';
import { sigCategory } from '@/lib/signals';
import type { BacktestRunRow, ClientRow } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Badge, Button, Card, EmptyState, KpiCard, SymbolLink } from '@/components/ui/Primitives';

interface BtSummary {
  round_trips?: number;
  win_rate?: number;
  realized_pnl?: number;
  total_return_pct?: number;
}

interface BtSignal {
  bar_time: number;
  action: string;
  reason?: string;
  price: number;
  sl?: number | null;
  qty?: number | null;
  round_pnl?: number | null;
}

interface BtResultPayload {
  ok: boolean;
  run?: BacktestRunRow;
  summary?: BtSummary;
  signals?: BtSignal[];
}

function isoOffset(daysAgo: number): string {
  const d = new Date(Date.now() - daysAgo * 86_400_000);
  return d.toISOString().slice(0, 10);
}

function parseSummary(raw: BacktestRunRow['summary']): BtSummary {
  if (!raw) return {};
  if (typeof raw === 'string') {
    try {
      return JSON.parse(raw) as BtSummary;
    } catch {
      return {};
    }
  }
  return raw as BtSummary;
}

export const BacktestPage: React.FC = () => {
  const openChart = useUiStore((s) => s.openChart);
  const [code, setCode] = useState('');
  const [resolved, setResolved] = useState<{ ok: boolean; symbol?: string; name?: string; msg?: string } | null>(null);
  const [startDate, setStartDate] = useState(() => isoOffset(365));
  const [endDate, setEndDate] = useState(() => isoOffset(0));
  const [clientId, setClientId] = useState('');
  const [activeRunId, setActiveRunId] = useState<string | null>(null);
  const [polling, setPolling] = useState(false);
  const [statusMsg, setStatusMsg] = useState('');
  const [result, setResult] = useState<BtResultPayload | null>(null);

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
  });

  const { data: runsData, refetch: refetchRuns } = useQuery({
    queryKey: ['backtest-runs'],
    queryFn: () => getJson<{ runs?: BacktestRunRow[] }>('api/web/backtest/runs?limit=50'),
  });
  const runs = runsData?.runs || [];

  const resolveCode = async (v: string) => {
    const s = v.trim();
    if (!s) {
      setResolved(null);
      return;
    }
    try {
      const d = await getJson<{ ok: boolean; symbol?: string; name?: string; msg?: string }>(
        `api/web/resolvesymbol?code=${encodeURIComponent(s)}`,
      );
      setResolved(d);
    } catch {
      setResolved(null);
    }
  };

  useEffect(() => {
    if (!polling || !activeRunId) return;
    let tries = 0;
    const timer = setInterval(async () => {
      tries++;
      try {
        const rr = await getJson<BtResultPayload>(`api/web/backtest/result?runId=${encodeURIComponent(activeRunId)}`);
        const st = rr.run?.status;
        if (st === 'done') {
          setPolling(false);
          setResult(rr);
          setStatusMsg('回测完成');
          toast.success(`回测完成：${rr.run?.symbol}`);
          void refetchRuns();
        } else if (st === 'failed' || st === 'timeout') {
          setPolling(false);
          setStatusMsg(`失败：${rr.run?.error || st}`);
          toast.error(`回测失败：${rr.run?.error || st}`);
          void refetchRuns();
        }
      } catch {
        // retry next tick
      }
      if (tries >= 60) {
        setPolling(false);
        setStatusMsg('等待超时（请确认 QMT 客户端在线）');
      }
    }, 2000);
    return () => clearInterval(timer);
  }, [polling, activeRunId, refetchRuns]);

  const handleRun = async () => {
    const sym = (resolved?.ok && resolved.symbol) || code.trim().toUpperCase();
    if (!sym) {
      toast.error('请输入股票代码');
      return;
    }
    const sd = parseInt(startDate.replace(/-/g, ''), 10);
    const ed = parseInt(endDate.replace(/-/g, ''), 10);
    if (!sd || !ed || sd > ed) {
      toast.error('起止日期无效');
      return;
    }
    setStatusMsg('下发中…');
    setResult(null);
    try {
      const r = await postJson<{ ok: boolean; run_id?: string; symbol?: string; name?: string; msg?: string }>(
        'api/web/backtest/run',
        { symbol: sym, start_date: sd, end_date: ed, clientId: clientId || null },
      );
      if (!r.ok || !r.run_id) {
        setStatusMsg(`下发失败：${r.msg || ''}`);
        toast.error(r.msg || '下发失败');
        return;
      }
      setActiveRunId(r.run_id);
      setPolling(true);
      setStatusMsg(`已下发 (${r.name || r.symbol})，等待在线客户端计算…`);
      void refetchRuns();
    } catch (ex) {
      const msg = ex instanceof Error ? ex.message : '下发失败';
      setStatusMsg(msg);
      toast.error(msg);
    }
  };

  const openRun = async (runId: string) => {
    try {
      const rr = await getJson<BtResultPayload>(`api/web/backtest/result?runId=${encodeURIComponent(runId)}`);
      if (rr.ok) {
        setActiveRunId(runId);
        setResult(rr);
        setStatusMsg('');
      }
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '读取回测失败');
    }
  };

  const sm = result?.summary || {};
  const sigs = result?.signals || [];

  return (
    <div className="space-y-4">
      <div>
        <h2 className="text-base font-bold tracking-tight">单股回测实验室</h2>
        <p className="text-xs text-[var(--ink-faint)]">
          任务下发至在线 QMT 客户端按历史数据回放（约 20 秒拾取），结果独立于实盘信号，可一键叠加到 K 线图复盘买卖点
        </p>
      </div>

      <Card>
        <div className="flex items-center gap-2.5 flex-wrap">
          <input
            className="term-input font-num w-36"
            placeholder="代码 如 600519"
            value={code}
            onChange={(e) => setCode(e.target.value)}
            onBlur={() => void resolveCode(code)}
          />
          {resolved && (
            <span className={cn('text-xs font-medium', resolved.ok ? 'text-up' : 'text-warn')}>
              {resolved.ok ? `✓ ${resolved.name}` : `✗ ${resolved.msg || '无效'}`}
            </span>
          )}
          <input type="date" className="term-input font-num" value={startDate} onChange={(e) => setStartDate(e.target.value)} />
          <span className="text-xs text-[var(--ink-faint)]">至</span>
          <input type="date" className="term-input font-num" value={endDate} onChange={(e) => setEndDate(e.target.value)} />
          <select className="term-select min-w-[180px]" value={clientId} onChange={(e) => setClientId(e.target.value)}>
            <option value="">自动（任一在线端）</option>
            {clients.map((c) => (
              <option key={c.client_id} value={c.client_id}>{c.name || c.account} ({c.account})</option>
            ))}
          </select>
          <Button variant="accent" size="sm" loading={polling} onClick={() => void handleRun()}>
            <Play className="w-3.5 h-3.5" /> 运行回测
          </Button>
          {statusMsg && <span className="text-xs text-[var(--info)]">{statusMsg}</span>}
        </div>
      </Card>

      {result && (
        <>
          <div className="grid grid-cols-2 lg:grid-cols-4 gap-3">
            <KpiCard label="完成回合数" value={sm.round_trips ?? '—'} sub={result.run ? `${result.run.start_date}–${result.run.end_date}` : ''} />
            <KpiCard
              label="胜率"
              value={sm.win_rate != null ? `${sm.win_rate}%` : '—'}
              valueClassName={sm.win_rate != null && sm.win_rate >= 50 ? 'text-up' : undefined}
            />
            <KpiCard label="已实现盈亏" value={fmtNum(sm.realized_pnl)} valueClassName={pnlClass(sm.realized_pnl)} />
            <KpiCard
              label="总收益率"
              value={sm.total_return_pct != null ? `${sm.total_return_pct >= 0 ? '+' : ''}${sm.total_return_pct}%` : '—'}
              valueClassName={pnlClass(sm.total_return_pct)}
            />
          </div>

          <Card
            title={`回测信号明细 · ${result.run?.symbol || ''} ${result.run?.name || ''} (${sigs.length} 条)`}
            actions={
              result.run?.symbol && (
                <Button
                  size="xs"
                  variant="accent"
                  onClick={() =>
                    openChart({
                      symbol: result.run!.symbol,
                      name: result.run!.name || undefined,
                      period: '60m',
                      backtestRunId: result.run!.run_id,
                    })
                  }
                >
                  <CandlestickChart className="w-3.5 h-3.5" /> 在 K 线图查看买卖点
                </Button>
              )
            }
            noPad
          >
            <div className="overflow-x-auto max-h-[380px]">
              <table className="term-table">
                <thead>
                  <tr>
                    <th>时间</th>
                    <th>类别</th>
                    <th className="text-right">价格</th>
                    <th className="text-right">止损</th>
                    <th className="text-right">数量</th>
                    <th className="text-right">回合盈亏</th>
                    <th>原因代码</th>
                  </tr>
                </thead>
                <tbody>
                  {sigs.map((o, i) => {
                    const cat = sigCategory({ action: o.action, reason: o.reason });
                    const isBuy = /入场|加仓|开仓|买入/.test(cat);
                    return (
                      <tr key={i}>
                        <td className="font-num text-xs text-[var(--ink-muted)]">{fmtSigTime(o.bar_time)}</td>
                        <td className={cn('font-semibold', isBuy ? 'text-up' : 'text-down')}>{cat}</td>
                        <td className="text-right font-num">{fmtNum(o.price)}</td>
                        <td className="text-right font-num text-[var(--ink-muted)]">{fmtNum(o.sl)}</td>
                        <td className="text-right font-num">{o.qty || '—'}</td>
                        <td className={cn('text-right font-num font-semibold', pnlClass(o.round_pnl))}>
                          {o.round_pnl != null ? fmtNum(o.round_pnl) : '—'}
                        </td>
                        <td className="font-num text-xs text-[var(--ink-faint)]">{o.reason || ''}</td>
                      </tr>
                    );
                  })}
                  {sigs.length === 0 && (
                    <tr>
                      <td colSpan={7}>
                        <EmptyState text="该区间无触发信号" />
                      </td>
                    </tr>
                  )}
                </tbody>
              </table>
            </div>
          </Card>
        </>
      )}

      <Card
        title={`历史回测记录 (${runs.length})`}
        actions={
          <Button size="xs" variant="ghost" onClick={() => void refetchRuns()}>
            <RefreshCw className="w-3.5 h-3.5" /> 刷新
          </Button>
        }
        noPad
      >
        <div className="overflow-x-auto">
          <table className="term-table">
            <thead>
              <tr>
                <th>时间</th>
                <th>标的</th>
                <th>区间</th>
                <th>状态</th>
                <th className="text-right">回合</th>
                <th className="text-right">胜率</th>
                <th className="text-right">总收益率</th>
                <th className="text-right">操作</th>
              </tr>
            </thead>
            <tbody>
              {runs.map((r) => {
                const s = parseSummary(r.summary);
                return (
                  <tr key={r.run_id} className={cn(activeRunId === r.run_id && 'bg-[var(--accent-bg)]!')}>
                    <td className="font-num text-xs text-[var(--ink-muted)]">{fmtTime(r.updated_at)}</td>
                    <td>
                      <SymbolLink symbol={r.symbol} name={r.name} backtestRunId={r.status === 'done' ? r.run_id : undefined} />
                    </td>
                    <td className="font-num text-xs text-[var(--ink-muted)]">
                      {r.start_date} – {r.end_date}
                    </td>
                    <td>
                      <Badge tone={r.status === 'done' ? 'down' : r.status === 'failed' ? 'up' : 'warn'}>{r.status}</Badge>
                    </td>
                    <td className="text-right font-num">{s.round_trips ?? '—'}</td>
                    <td className="text-right font-num">{s.win_rate != null ? `${s.win_rate}%` : '—'}</td>
                    <td className={cn('text-right font-num font-semibold', pnlClass(s.total_return_pct))}>
                      {s.total_return_pct != null ? `${s.total_return_pct >= 0 ? '+' : ''}${s.total_return_pct}%` : '—'}
                    </td>
                    <td className="text-right whitespace-nowrap space-x-1">
                      <Button size="xs" variant="ghost" onClick={() => void openRun(r.run_id)}>
                        <Eye className="w-3 h-3" /> 明细
                      </Button>
                      {r.status === 'done' && (
                        <Button
                          size="xs"
                          variant="primary"
                          onClick={() => openChart({ symbol: r.symbol, name: r.name || undefined, period: '60m', backtestRunId: r.run_id })}
                        >
                          <CandlestickChart className="w-3 h-3" /> K线
                        </Button>
                      )}
                    </td>
                  </tr>
                );
              })}
              {runs.length === 0 && (
                <tr>
                  <td colSpan={8}>
                    <EmptyState text="暂无历史回测" />
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </Card>
    </div>
  );
};
