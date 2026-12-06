import React, { useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Plus, RefreshCw, ArrowUpDown, Download, Check, X } from 'lucide-react';
import type * as echarts from 'echarts';
import { getJson, postJson } from '@/lib/http';
import {
  boardLimitPct,
  boardOf,
  cn,
  exportCsv,
  fmtMoney,
  fmtNum,
  fmtPct,
  fmtSigned,
  isStarBoard,
  planKindCn,
  planStatusCn,
  pnlClass,
  previewLotQty,
  truthy,
} from '@/lib/format';
import type { ClientRow, PlanRow, PoolEntry, PositionRow, PositionsDetailResponse } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Badge, Button, Card, ConfirmDialog, EmptyState, Modal, Switch, SymbolLink } from '@/components/ui/Primitives';
import { EChartBox, chartColors } from '@/components/ui/EChartBox';

type SortKey = 'market_value' | 'pnl' | 'pnl_pct' | 'symbol';

export const PositionsPage: React.FC = () => {
  const qc = useQueryClient();
  const { theme, unitCompact, openChart } = useUiStore();
  const [clientId, setClientId] = useState('');
  const [planClient, setPlanClient] = useState('');
  const [includeDone, setIncludeDone] = useState(false);
  const [sortKey, setSortKey] = useState<SortKey>('market_value');
  const [sortAsc, setSortAsc] = useState(false);
  const [showVisuals, setShowVisuals] = useState(true);

  // Manual buy / sell modal states
  const [buyDlg, setBuyDlg] = useState<{ open: boolean; symbol: string; name: string; price?: number }>({
    open: false,
    symbol: '',
    name: '',
  });
  const [buyCode, setBuyCode] = useState('');
  const [buyResolved, setBuyResolved] = useState<{ ok: boolean; symbol?: string; name?: string; msg?: string } | null>(null);
  const [buyTargetClient, setBuyTargetClient] = useState('');
  const [buyMode, setBuyMode] = useState<'amount' | 'shares'>('amount');
  const [buyVal, setBuyVal] = useState('');

  const [sellDlg, setSellDlg] = useState<{ open: boolean; symbol: string; name: string; canUse: number; price?: number }>({
    open: false,
    symbol: '',
    name: '',
    canUse: 0,
  });
  const [sellMode, setSellMode] = useState<'full' | 'half' | 'third' | 'pct' | 'amount'>('full');
  const [sellVal, setSellVal] = useState('');

  const [closeDlg, setCloseDlg] = useState<{ open: boolean; symbol: string; name: string }>({
    open: false,
    symbol: '',
    name: '',
  });

  // Add price plan modal
  const [planDlg, setPlanDlg] = useState(false);
  const [plCid, setPlCid] = useState('');
  const [plCode, setPlCode] = useState('');
  const [plSide, setPlSide] = useState<'buy' | 'sell'>('buy');
  const [plTrig, setPlTrig] = useState<'le' | 'ge'>('le');
  const [plTarget, setPlTarget] = useState('');
  const [plQty, setPlQty] = useState('0');

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
  });

  const { data: pool = [] } = useQuery({
    queryKey: ['pool'],
    queryFn: () => getJson<PoolEntry[]>('api/web/pool'),
  });

  const qPos = clientId ? `?clientId=${encodeURIComponent(clientId)}` : '';
  const { data: posData, refetch: refetchPos } = useQuery({
    queryKey: ['positions', clientId],
    queryFn: () => getJson<PositionsDetailResponse>(`api/web/report/positions${qPos}`),
  });

  const { data: plans = [], refetch: refetchPlans } = useQuery({
    queryKey: ['plans', planClient, includeDone],
    queryFn: () => {
      const p = new URLSearchParams({ includeDone: includeDone ? '1' : '0' });
      if (planClient) p.set('clientId', planClient);
      return getJson<PlanRow[]>(`api/web/plans?${p.toString()}`);
    },
  });

  const poolMap = useMemo(() => {
    const m = new Map<string, PoolEntry>();
    for (const e of pool || []) if (e.symbol) m.set(e.symbol, e);
    return m;
  }, [pool]);

  const sortedPositions = useMemo(() => {
    const rows = [...(posData?.positions || [])];
    rows.sort((a, b) => {
      let d = 0;
      if (sortKey === 'symbol') d = (a.symbol || '').localeCompare(b.symbol || '');
      else d = Number(a[sortKey] ?? 0) - Number(b[sortKey] ?? 0);
      return sortAsc ? d : -d;
    });
    return rows;
  }, [posData, sortKey, sortAsc]);

  const toggleSort = (k: SortKey) => {
    if (sortKey === k) setSortAsc((v) => !v);
    else {
      setSortKey(k);
      setSortAsc(false);
    }
  };

  // Buy power (bottleneck min across authorized clients when global)
  const buyPower = useMemo(() => {
    const accs = posData?.accounts || [];
    if (buyTargetClient) {
      const a = accs.find((x) => x.client_id === buyTargetClient);
      return Number(a?.buy_power ?? 0);
    }
    const authIds = new Set(clients.filter((c) => truthy(c.authorized)).map((c) => c.client_id));
    const vals = accs.filter((a) => a.client_id && authIds.has(a.client_id)).map((a) => Number(a.buy_power ?? 0));
    return vals.length ? Math.min(...vals) : 0;
  }, [posData, clients, buyTargetClient]);

  // Treemap option (market value sized, A-share PnL% colored)
  const treemapOption = useMemo<echarts.EChartsOption>(() => {
    const cc = chartColors(theme);
    const agg = new Map<string, { symbol: string; name: string; mv: number; pnl: number }>();
    for (const p of posData?.positions || []) {
      const mv = Number(p.market_value ?? 0);
      if (mv <= 0) continue;
      const cur = agg.get(p.symbol) || { symbol: p.symbol, name: p.name || p.symbol, mv: 0, pnl: 0 };
      cur.mv += mv;
      cur.pnl += Number(p.pnl ?? 0);
      agg.set(p.symbol, cur);
    }
    const items = Array.from(agg.values()).map((it) => {
      const cost = it.mv - it.pnl;
      const ratio = cost > 0 ? it.pnl / cost : 0;
      const intensity = Math.min(1, Math.abs(ratio) / 0.12);
      const color =
        ratio > 0.0005
          ? `rgba(240, 82, 82, ${0.28 + intensity * 0.56})`
          : ratio < -0.0005
            ? `rgba(34, 197, 139, ${0.28 + intensity * 0.56})`
            : 'rgba(100,116,139,0.35)';
      return {
        name: it.name,
        symbol: it.symbol,
        value: Number(it.mv.toFixed(0)),
        pnlRatio: ratio,
        pnl: it.pnl,
        itemStyle: { color, borderColor: theme === 'dark' ? '#0d1219' : '#f8fafc', borderWidth: 2, borderRadius: 4 },
      };
    });
    return {
      tooltip: {
        backgroundColor: cc.tooltipBg,
        borderColor: cc.tooltipBorder,
        textStyle: { color: cc.tooltipText, fontSize: 12 },
        formatter: (params: unknown) => {
          const d = (params as { data?: { symbol?: string; name?: string; value?: number; pnl?: number; pnlRatio?: number } }).data;
          if (!d) return '';
          return `<b>${d.name}</b> (${d.symbol})<br/>市值：${fmtMoney(d.value, unitCompact)}<br/>浮盈：${fmtSigned(d.pnl, unitCompact)} (${fmtPct(d.pnlRatio, true)})`;
        },
      },
      series: [
        {
          type: 'treemap',
          roam: false,
          nodeClick: false,
          breadcrumb: { show: false },
          left: 2,
          right: 2,
          top: 2,
          bottom: 2,
          label: {
            show: true,
            color: theme === 'dark' ? '#f8fafc' : '#0f172a',
            fontSize: 11.5,
            fontWeight: 600,
            formatter: (params: unknown) => {
              const d = (params as { data?: { name?: string; pnlRatio?: number } }).data;
              if (!d) return '';
              return `${d.name}\n${fmtPct(d.pnlRatio, true, 1)}`;
            },
          },
          data: items,
        },
      ],
    };
  }, [posData, theme, unitCompact]);

  // Sector ring chart
  const sectorOption = useMemo<echarts.EChartsOption>(() => {
    const cc = chartColors(theme);
    const bySec = new Map<string, number>();
    for (const p of posData?.positions || []) {
      const mv = Number(p.market_value ?? 0);
      if (mv <= 0) continue;
      const sec = poolMap.get(p.symbol)?.sector || boardOf(p.symbol) || '未分类';
      bySec.set(sec, (bySec.get(sec) || 0) + mv);
    }
    const data = Array.from(bySec.entries())
      .sort((a, b) => b[1] - a[1])
      .map(([name, value]) => ({ name, value: Number(value.toFixed(0)) }));
    return {
      tooltip: {
        trigger: 'item',
        backgroundColor: cc.tooltipBg,
        borderColor: cc.tooltipBorder,
        textStyle: { color: cc.tooltipText, fontSize: 12 },
        formatter: '{b}: {c} ({d}%)',
      },
      legend: {
        type: 'scroll',
        orient: 'vertical',
        right: 4,
        top: 'middle',
        textStyle: { color: cc.text, fontSize: 11 },
      },
      series: [
        {
          type: 'pie',
          radius: ['46%', '74%'],
          center: ['34%', '50%'],
          itemStyle: { borderRadius: 4, borderColor: theme === 'dark' ? '#161e2a' : '#fff', borderWidth: 1.5 },
          label: { show: false },
          data,
        },
      ],
    };
  }, [posData, poolMap, theme]);

  const handleToggleAdd = async (p: PositionRow, next: boolean) => {
    try {
      const r = await postJson<{ ok: boolean; msg?: string }>('api/web/pooladd', {
        symbol: p.symbol,
        name: p.name || '',
        allow: next,
      });
      if (!r.ok) toast.error(r.msg || '设置失败');
      else void qc.invalidateQueries({ queryKey: ['pool'] });
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '设置失败');
    }
  };

  const handleToggleTakeover = async (p: PositionRow, next: boolean) => {
    try {
      const r = await postJson<{ ok: boolean; msg?: string }>('api/web/pooltakeover', {
        symbol: p.symbol,
        name: p.name || '',
        on: next,
      });
      if (!r.ok) toast.error(r.msg || '设置失败');
      else void qc.invalidateQueries({ queryKey: ['pool'] });
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '设置失败');
    }
  };

  const handleWeight = async (p: PositionRow, raw: number) => {
    const weight = Math.max(0, Math.min(9, Number.isFinite(raw) ? Math.round(raw) : 5));
    try {
      const r = await postJson<{ ok: boolean; msg?: string }>('api/web/poolweight', {
        symbol: p.symbol,
        name: p.name || '',
        weight,
      });
      if (r.ok) {
        toast.success(`${p.symbol} 权重已更新为 ${weight}`);
        void qc.invalidateQueries({ queryKey: ['pool'] });
      } else toast.error(r.msg || '更新失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '更新失败');
    }
  };

  const openBuy = (symbol = '', name = '', price?: number) => {
    setBuyDlg({ open: true, symbol, name, price });
    setBuyCode(symbol);
    setBuyResolved(symbol ? { ok: true, symbol, name } : null);
    setBuyTargetClient(clientId);
    setBuyMode('amount');
    setBuyVal('');
  };

  const resolveBuyCode = async (raw: string) => {
    const code = raw.trim();
    if (!code) {
      setBuyResolved(null);
      return;
    }
    try {
      const d = await getJson<{ ok: boolean; symbol?: string; name?: string; msg?: string }>(
        `api/web/resolvesymbol?code=${encodeURIComponent(code)}`,
      );
      setBuyResolved(d);
    } catch {
      setBuyResolved({ ok: false, msg: '解析失败' });
    }
  };

  const submitBuy = async () => {
    const sym = (buyResolved?.ok && buyResolved.symbol) || buyDlg.symbol || buyCode.trim().toUpperCase();
    if (!sym) {
      toast.error('请输入股票代码');
      return;
    }
    const v = Number(buyVal);
    if (!(v > 0)) {
      toast.error('请输入有效的买入数量或金额');
      return;
    }
    const finalVal = buyMode === 'amount' && buyPower > 0 && v > buyPower ? Math.floor(buyPower) : v;
    if (buyMode === 'shares' && previewLotQty(sym, 'buy', v) <= 0) {
      toast.error(isStarBoard(sym) ? '科创板买入最低 200 股' : '主板/创业板买入最低 100 股');
      return;
    }
    try {
      const r = await postJson<{ ok: boolean; dispatched?: number; msg?: string }>('api/web/manualorder', {
        clientId: buyTargetClient || null,
        symbol: sym,
        side: 'buy',
        sizeMode: buyMode,
        sizeValue: finalVal,
      });
      if (r.ok) {
        toast.success(`已下发买入指令给 ${r.dispatched ?? 0} 个客户端`);
        setBuyDlg({ open: false, symbol: '', name: '' });
      } else toast.error(r.msg || '下发失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '下发失败');
    }
  };

  const submitSell = async () => {
    const v = sellMode === 'pct' || sellMode === 'amount' ? Number(sellVal) : 0;
    if ((sellMode === 'pct' || sellMode === 'amount') && !(v > 0)) {
      toast.error('请输入有效数值');
      return;
    }
    try {
      const r = await postJson<{ ok: boolean; dispatched?: number; msg?: string }>('api/web/manualorder', {
        clientId: clientId || null,
        symbol: sellDlg.symbol,
        side: 'sell',
        sizeMode: sellMode,
        sizeValue: v,
      });
      if (r.ok) {
        toast.success(`已下发卖出指令给 ${r.dispatched ?? 0} 个客户端`);
        setSellDlg({ open: false, symbol: '', name: '', canUse: 0 });
      } else toast.error(r.msg || '下发失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '下发失败');
    }
  };

  const submitClose = async () => {
    try {
      const r = await postJson<{ ok: boolean; dispatched?: number; msg?: string }>('api/web/manualorder', {
        clientId: clientId || null,
        symbol: closeDlg.symbol,
        side: 'sell',
        sizeMode: 'full',
        sizeValue: 0,
      });
      if (r.ok) toast.success(`已下发全平指令给 ${r.dispatched ?? 0} 个客户端`);
      else toast.error(r.msg || '下发失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '下发失败');
    } finally {
      setCloseDlg({ open: false, symbol: '', name: '' });
    }
  };

  const submitPlan = async () => {
    const target = Number(plTarget);
    if (!plCid || !plCode.trim() || !(target > 0)) {
      toast.error('请填写客户、代码和目标价');
      return;
    }
    try {
      const r = await postJson<{ ok: boolean; msg?: string }>('api/web/plans/add', {
        clientId: plCid,
        symbol: plCode.trim().toUpperCase(),
        side: plSide,
        trigger_dir: plTrig,
        target,
        qty: Number(plQty) || 0,
      });
      if (r.ok) {
        toast.success('已下发到价计划（客户端上线后生效）');
        setPlanDlg(false);
        setPlCode('');
        setPlTarget('');
        void refetchPlans();
      } else toast.error(r.msg || '添加失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '添加失败');
    }
  };

  const clientNameOf = (cid: string) => {
    const c = clients.find((x) => x.client_id === cid);
    return c ? c.name || c.account : cid;
  };

  const effectiveBuySym = (buyResolved?.ok && buyResolved.symbol) || buyDlg.symbol || buyCode;
  const normalizedSharePreview =
    buyMode === 'shares' && effectiveBuySym ? previewLotQty(effectiveBuySym, 'buy', Number(buyVal) || 0) : null;

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">持仓与下单台 · FVG 计划</h2>
          <p className="text-xs text-[var(--ink-faint)]">
            人工下单采用按现价 0.2% 自适应追价限价（封顶 ±2% 价格笼子），受 实盘 + 授权 + 运行 三锁约束
          </p>
        </div>
        <div className="flex items-center gap-2 flex-wrap">
          <Button size="xs" variant="ghost" onClick={() => setShowVisuals((v) => !v)}>
            {showVisuals ? '收起热力图' : '展开热力图'}
          </Button>
          <select className="term-select min-w-[200px]" value={clientId} onChange={(e) => setClientId(e.target.value)}>
            <option value="">全部账户（全局）</option>
            {clients.map((c) => (
              <option key={c.client_id} value={c.client_id}>
                {c.name || c.account} ({c.account})
              </option>
            ))}
          </select>
          <Button size="sm" variant="ghost" onClick={() => void refetchPos()}>
            <RefreshCw className="w-3.5 h-3.5" />
          </Button>
          <Button
            size="sm"
            variant="ghost"
            onClick={() =>
              exportCsv(
                `positions_${new Date().toISOString().slice(0, 10)}.csv`,
                ['客户', '代码', '名称', '数量', '可用', '成本', '现价', '市值', '浮盈', '盈亏%'],
                sortedPositions.map((p) => [
                  p.client_name || '',
                  p.symbol,
                  p.name || '',
                  p.volume,
                  p.can_use_volume,
                  p.avg_cost ?? '',
                  p.price ?? '',
                  p.market_value ?? '',
                  p.pnl ?? '',
                  p.pnl_pct != null ? (p.pnl_pct * 100).toFixed(2) + '%' : '',
                ]),
              )
            }
          >
            <Download className="w-3.5 h-3.5" /> 导出
          </Button>
          <Button size="sm" variant="accent" onClick={() => openBuy()}>
            <Plus className="w-3.5 h-3.5" /> 手动建仓
          </Button>
        </div>
      </div>

      {/* Holdings Treemap + Sector Ring */}
      {showVisuals && sortedPositions.length > 0 && (
        <div className="grid grid-cols-1 lg:grid-cols-12 gap-4">
          <Card title="持仓市值 · 盈亏热力图" subtitle="面积=市值，颜色=浮盈比例（红盈绿亏），点击区块打开 K 线" className="lg:col-span-8">
            <EChartBox
              height={220}
              option={treemapOption}
              onClick={(p) => {
                const d = (p as { data?: { symbol?: string; name?: string } }).data;
                if (d?.symbol) openChart({ symbol: d.symbol, name: d.name, period: '60m', clientId: clientId || undefined });
              }}
            />
          </Card>
          <Card title="板块 / 市场暴露分布" subtitle="监控单一行业集中度" className="lg:col-span-4">
            <EChartBox height={220} option={sectorOption} />
          </Card>
        </div>
      )}

      {/* Positions Table */}
      <Card title={`持仓管理 (${sortedPositions.length})`} noPad>
        <div className="overflow-x-auto">
          <table className="term-table">
            <thead>
              <tr>
                <th>客户</th>
                <th className="cursor-pointer" onClick={() => toggleSort('symbol')}>
                  <span className="inline-flex items-center gap-1">标的 <ArrowUpDown className="w-3 h-3" /></span>
                </th>
                <th className="text-right">数量 / 可用</th>
                <th className="text-right">成本 / 现价</th>
                <th className="text-right cursor-pointer" onClick={() => toggleSort('market_value')}>
                  <span className="inline-flex items-center justify-end gap-1">市值 <ArrowUpDown className="w-3 h-3" /></span>
                </th>
                <th className="text-right cursor-pointer" onClick={() => toggleSort('pnl')}>
                  <span className="inline-flex items-center justify-end gap-1">浮盈 <ArrowUpDown className="w-3 h-3" /></span>
                </th>
                <th className="text-right cursor-pointer" onClick={() => toggleSort('pnl_pct')}>
                  <span className="inline-flex items-center justify-end gap-1">盈亏% <ArrowUpDown className="w-3 h-3" /></span>
                </th>
                <th className="text-center" title="权重 0~9（全局值，9=盘前涨停价保成交）">权重</th>
                <th className="text-center">允许加仓</th>
                <th className="text-center" title="系统买入默认跟随池自动止损；人工买入可手动开启接管止损">接管止损</th>
                <th className="text-right">操作</th>
              </tr>
            </thead>
            <tbody>
              {sortedPositions.map((p, i) => {
                const pe = poolMap.get(p.symbol);
                const wt = pe?.weight ?? 5;
                const sysm = truthy(p.system_managed);
                return (
                  <tr key={`${p.client_id || i}-${p.symbol}`}>
                    <td className="text-xs text-[var(--ink-muted)]">{p.client_name || ''}</td>
                    <td>
                      <SymbolLink symbol={p.symbol} name={p.name} clientId={p.client_id || clientId || undefined} />
                      <div className="text-[10.5px] text-[var(--ink-faint)]">{pe?.sector || boardOf(p.symbol)}</div>
                    </td>
                    <td className="text-right font-num">
                      <div>{p.volume}</div>
                      <div className="text-[11px] text-[var(--ink-faint)]">{p.can_use_volume}</div>
                    </td>
                    <td className="text-right font-num">
                      <div className="text-[var(--ink-muted)]">{fmtNum(p.avg_cost)}</div>
                      <div className="font-semibold">{fmtNum(p.price)}</div>
                    </td>
                    <td className="text-right font-num">{fmtMoney(p.market_value, unitCompact)}</td>
                    <td className={cn('text-right font-num font-semibold', pnlClass(p.pnl))}>
                      {fmtSigned(p.pnl, unitCompact)}
                    </td>
                    <td className={cn('text-right font-num font-semibold', pnlClass(p.pnl_pct))}>
                      {fmtPct(p.pnl_pct, true)}
                    </td>
                    <td className="text-center">
                      {!clientId ? (
                        <input
                          type="number"
                          min={0}
                          max={9}
                          defaultValue={wt}
                          key={`${p.symbol}-w-${wt}`}
                          onBlur={(e) => {
                            const nv = parseInt(e.target.value, 10);
                            if (nv !== wt) void handleWeight(p, nv);
                          }}
                          className="term-input w-12 text-center font-num py-1 px-1"
                        />
                      ) : (
                        <span className="font-num text-xs text-[var(--ink-muted)]">{wt}</span>
                      )}
                    </td>
                    <td className="text-center">
                      <Switch checked={Boolean(pe?.auto_add)} onChange={(v) => void handleToggleAdd(p, v)} />
                    </td>
                    <td className="text-center">
                      <Switch
                        checked={sysm ? Boolean(pe?.auto_sl) : Boolean(pe?.takeover_stop)}
                        disabled={sysm}
                        title={sysm ? '系统买入：自动跟随股票池止损设置' : '人工买入：开启后遇卖出/止损信号即使亏损也离场'}
                        onChange={(v) => void handleToggleTakeover(p, v)}
                      />
                    </td>
                    <td className="text-right whitespace-nowrap space-x-1">
                      <Button size="xs" variant="danger" onClick={() => openBuy(p.symbol, p.name || '', p.price ?? undefined)}>
                        买入
                      </Button>
                      <Button
                        size="xs"
                        variant="success"
                        onClick={() => {
                          setSellDlg({ open: true, symbol: p.symbol, name: p.name || '', canUse: p.can_use_volume, price: p.price ?? undefined });
                          setSellMode('full');
                          setSellVal('');
                        }}
                      >
                        卖出
                      </Button>
                      <Button
                        size="xs"
                        variant="ghost"
                        onClick={() => setCloseDlg({ open: true, symbol: p.symbol, name: p.name || '' })}
                      >
                        平仓
                      </Button>
                    </td>
                  </tr>
                );
              })}
              {sortedPositions.length === 0 && (
                <tr>
                  <td colSpan={11}>
                    <EmptyState text="当前无持仓" />
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </Card>

      {/* Plans Panel */}
      <Card
        title={`FVG 分层与到价计划任务 (${plans.length})`}
        subtitle="5 日高位信号按 FVG / MA50 回落分批建仓；52 周新高无 FVG 需在此人工确认执行"
        actions={
          <>
            <select className="term-select min-w-[180px]" value={planClient} onChange={(e) => setPlanClient(e.target.value)}>
              <option value="">全部账户</option>
              {clients.map((c) => (
                <option key={c.client_id} value={c.client_id}>
                  {c.name || c.account}
                </option>
              ))}
            </select>
            <Switch checked={includeDone} onChange={setIncludeDone} label={<span className="text-xs text-[var(--ink-muted)]">含已完成</span>} />
            <Button
              size="xs"
              variant="primary"
              onClick={() => {
                setPlCid(planClient || clients[0]?.client_id || '');
                setPlanDlg(true);
              }}
            >
              <Plus className="w-3.5 h-3.5" /> 添加到价计划
            </Button>
          </>
        }
        noPad
      >
        <div className="overflow-x-auto">
          <table className="term-table">
            <thead>
              <tr>
                <th>账户</th>
                <th>标的</th>
                <th>方向</th>
                <th>类型</th>
                <th>触发条件</th>
                <th className="text-right">数量</th>
                <th>状态</th>
                <th>来源</th>
                <th className="text-right">操作</th>
              </tr>
            </thead>
            <tbody>
              {plans.map((p) => {
                const cond =
                  p.kind === 'manual_confirm'
                    ? '52周新高无 FVG，待人工确认'
                    : p.kind === 'star_sell'
                      ? (p.note || '').includes('half')
                        ? '流星线卖一半'
                        : '流星线次日 9:15 整仓卖'
                      : p.kind === 'price'
                        ? `价 ${p.trigger_dir === 'ge' ? '≥' : '≤'} ${fmtNum(p.target)}`
                        : `回落至 ${fmtNum(p.target)}${p.stop != null ? ` · 跌破 ${fmtNum(p.stop)} 放弃` : ''}${(p.tier_now || 0) > 0 ? `（已建 ${Math.round((p.tier_now || 0) * 100)}%）` : '（全仓等待）'}`;
                const active = p.status === 'pending' || p.status === 'confirm_wait';
                return (
                  <tr key={p.plan_id}>
                    <td className="text-xs">{clientNameOf(p.client_id)}</td>
                    <td>
                      <SymbolLink symbol={p.symbol} name={p.name} clientId={p.client_id} />
                    </td>
                    <td>
                      <Badge tone={p.side === 'buy' ? 'up' : 'down'}>{p.side === 'buy' ? '买' : '卖'}</Badge>
                    </td>
                    <td className="text-xs">{planKindCn(p.kind)}</td>
                    <td className="text-xs text-[var(--ink-muted)] font-num">{cond}</td>
                    <td className="text-right font-num">{p.qty || 0}</td>
                    <td>
                      <Badge tone={p.status === 'confirm_wait' ? 'warn' : p.status === 'filled' ? 'up' : p.status === 'pending' ? 'info' : 'neutral'}>
                        {planStatusCn(p.status)}
                      </Badge>
                    </td>
                    <td className="text-xs text-[var(--ink-faint)]">{p.source === 'user' ? '手动' : '策略'}</td>
                    <td className="text-right whitespace-nowrap space-x-1">
                      {active && p.kind === 'manual_confirm' && (
                        <Button
                          size="xs"
                          variant="accent"
                          onClick={async () => {
                            const r = await postJson<{ ok: boolean }>('api/web/plans/confirm', { planId: p.plan_id });
                            if (r.ok) {
                              toast.success('已下发确认执行');
                              void refetchPlans();
                            }
                          }}
                        >
                          <Check className="w-3 h-3" /> 确认
                        </Button>
                      )}
                      {active && (
                        <Button
                          size="xs"
                          variant="danger"
                          onClick={async () => {
                            await postJson('api/web/plans/cancel', { planId: p.plan_id });
                            toast.success('已取消计划');
                            void refetchPlans();
                          }}
                        >
                          <X className="w-3 h-3" /> 取消
                        </Button>
                      )}
                    </td>
                  </tr>
                );
              })}
              {plans.length === 0 && (
                <tr>
                  <td colSpan={9}>
                    <EmptyState text="暂无计划任务" />
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
      </Card>

      {/* Manual Buy Modal */}
      <Modal
        open={buyDlg.open}
        onClose={() => setBuyDlg({ open: false, symbol: '', name: '' })}
        title={
          <span>
            人工买入 <span className="font-num text-[var(--accent)]">{effectiveBuySym}</span>{' '}
            <span className="text-[var(--ink-muted)]">{buyResolved?.name || buyDlg.name}</span>
          </span>
        }
        subtitle="自适应追价限价（步长 0.2% · 封顶 ±2%），A 股涨跌停与科创板 200 股规则自动校验"
        footer={
          <>
            <Button variant="ghost" onClick={() => setBuyDlg({ open: false, symbol: '', name: '' })}>取消</Button>
            <Button variant="danger" onClick={() => void submitBuy()}>确认买入</Button>
          </>
        }
      >
        <div className="space-y-3.5 text-xs">
          {!buyDlg.symbol && (
            <div>
              <label className="block text-[var(--ink-muted)] mb-1">股票代码</label>
              <div className="flex items-center gap-2">
                <input
                  className="term-input font-num flex-1"
                  placeholder="如 600519 或 688981.SH"
                  value={buyCode}
                  onChange={(e) => setBuyCode(e.target.value)}
                  onBlur={() => void resolveBuyCode(buyCode)}
                />
                <Button size="sm" variant="ghost" onClick={() => void resolveBuyCode(buyCode)}>解析</Button>
              </div>
              {buyResolved && (
                <div className={cn('mt-1', buyResolved.ok ? 'text-up' : 'text-warn')}>
                  {buyResolved.ok ? `✓ ${buyResolved.name} (${buyResolved.symbol}) · ${boardOf(buyResolved.symbol || '')} (±${boardLimitPct(buyResolved.symbol || '') * 100}%)` : `✗ ${buyResolved.msg || '无效代码'}`}
                </div>
              )}
            </div>
          )}
          <div>
            <label className="block text-[var(--ink-muted)] mb-1">买入对象</label>
            <select className="term-select w-full" value={buyTargetClient} onChange={(e) => setBuyTargetClient(e.target.value)}>
              <option value="">全局（所有已授权客户端）</option>
              {clients.filter((c) => truthy(c.authorized)).map((c) => (
                <option key={c.client_id} value={c.client_id}>
                  {c.name || c.account} ({c.account})
                </option>
              ))}
            </select>
            <div className="mt-1 text-[var(--ink-faint)] font-num">
              可用买入资金：<b className="text-[var(--accent)]">{fmtNum(buyPower)}</b> 元（现金+融资购买力）
            </div>
          </div>
          <div className="flex gap-4">
            <label className="flex items-center gap-1.5 cursor-pointer">
              <input type="radio" checked={buyMode === 'amount'} onChange={() => setBuyMode('amount')} /> 按金额 (元)
            </label>
            <label className="flex items-center gap-1.5 cursor-pointer">
              <input type="radio" checked={buyMode === 'shares'} onChange={() => setBuyMode('shares')} /> 按股数 (股)
            </label>
          </div>
          <div className="flex items-center gap-2">
            <input
              type="number"
              className="term-input font-num flex-1"
              placeholder={buyMode === 'amount' ? '输入金额（元）' : isStarBoard(effectiveBuySym) ? '科创板最低 200 股，步长 1' : '100 股整数倍'}
              value={buyVal}
              onChange={(e) => setBuyVal(e.target.value)}
            />
            {buyMode === 'amount' && (
              <Button size="sm" variant="ghost" onClick={() => setBuyVal(String(Math.floor(buyPower)))}>
                最大可用
              </Button>
            )}
          </div>
          {buyMode === 'amount' && Number(buyVal) > buyPower && buyPower > 0 && (
            <div className="p-2 rounded bg-[var(--warn-bg)] text-[var(--warn)] border border-[var(--warn-border)]">
              输入金额超出可用购买力，提交时将自动封顶为 {fmtNum(Math.floor(buyPower))} 元。
            </div>
          )}
          {normalizedSharePreview !== null && Number(buyVal) > 0 && (
            <div className="p-2 rounded bg-[var(--surface-2)] text-[var(--ink-muted)] font-num">
              规整后下单股数：<b className="text-[var(--ink)]">{normalizedSharePreview}</b> 股
              {isStarBoard(effectiveBuySym) ? '（科创板 ≥200 股，1 股步长）' : '（100 股整手）'}
            </div>
          )}
        </div>
      </Modal>

      {/* Manual Sell Modal */}
      <Modal
        open={sellDlg.open}
        onClose={() => setSellDlg({ open: false, symbol: '', name: '', canUse: 0 })}
        title={
          <span>
            人工卖出 <span className="font-num text-[var(--accent)]">{sellDlg.symbol}</span> {sellDlg.name}
          </span>
        }
        subtitle={`可用 ${sellDlg.canUse} 股 · 作用范围：${clientId ? clientNameOf(clientId) : '所有持有该股的客户端'}`}
        footer={
          <>
            <Button variant="ghost" onClick={() => setSellDlg({ open: false, symbol: '', name: '', canUse: 0 })}>取消</Button>
            <Button variant="success" onClick={() => void submitSell()}>确认卖出</Button>
          </>
        }
      >
        <div className="space-y-2.5 text-xs">
          {(
            [
              ['full', '全平（保留不足 100 股零股清仓）'],
              ['half', '卖出 ½ 持仓'],
              ['third', '卖出 ⅓ 持仓'],
              ['pct', '自定义比例 (%)'],
              ['amount', '指定金额 (元)'],
            ] as const
          ).map(([k, lbl]) => (
            <label key={k} className="flex items-center gap-2 cursor-pointer p-2 rounded-lg bg-[var(--bg)] border border-[var(--border)]">
              <input type="radio" checked={sellMode === k} onChange={() => setSellMode(k)} />
              <span className="flex-1">{lbl}</span>
            </label>
          ))}
          {(sellMode === 'pct' || sellMode === 'amount') && (
            <input
              type="number"
              className="term-input font-num w-full"
              placeholder={sellMode === 'pct' ? '输入百分比，如 25' : '输入金额（元）'}
              value={sellVal}
              onChange={(e) => setSellVal(e.target.value)}
            />
          )}
        </div>
      </Modal>

      {/* Close Confirm */}
      <ConfirmDialog
        open={closeDlg.open}
        onClose={() => setCloseDlg({ open: false, symbol: '', name: '' })}
        onConfirm={submitClose}
        title={`确认全平 ${closeDlg.symbol} ${closeDlg.name}`}
        description={`将向${clientId ? `账户 ${clientNameOf(clientId)}` : '所有持有该股的客户端'}下发全平卖出指令（含零股清仓）。`}
        confirmLabel="确认平仓"
      />

      {/* Add Price Plan Modal */}
      <Modal
        open={planDlg}
        onClose={() => setPlanDlg(false)}
        title="添加到价买卖计划"
        widthClass="max-w-[460px]"
        footer={
          <>
            <Button variant="ghost" onClick={() => setPlanDlg(false)}>取消</Button>
            <Button variant="accent" onClick={() => void submitPlan()}>添加计划</Button>
          </>
        }
      >
        <div className="grid grid-cols-2 gap-3 text-xs">
          <div className="col-span-2">
            <label className="block text-[var(--ink-muted)] mb-1">客户</label>
            <select className="term-select w-full" value={plCid} onChange={(e) => setPlCid(e.target.value)}>
              {clients.map((c) => (
                <option key={c.client_id} value={c.client_id}>{c.name || c.account} ({c.account})</option>
              ))}
            </select>
          </div>
          <div>
            <label className="block text-[var(--ink-muted)] mb-1">股票代码</label>
            <input className="term-input font-num w-full" placeholder="600519.SH" value={plCode} onChange={(e) => setPlCode(e.target.value)} />
          </div>
          <div>
            <label className="block text-[var(--ink-muted)] mb-1">方向</label>
            <select className="term-select w-full" value={plSide} onChange={(e) => setPlSide(e.target.value as 'buy' | 'sell')}>
              <option value="buy">买入</option>
              <option value="sell">卖出</option>
            </select>
          </div>
          <div>
            <label className="block text-[var(--ink-muted)] mb-1">触发条件</label>
            <select className="term-select w-full" value={plTrig} onChange={(e) => setPlTrig(e.target.value as 'le' | 'ge')}>
              <option value="le">价格 ≤ 目标价</option>
              <option value="ge">价格 ≥ 目标价</option>
            </select>
          </div>
          <div>
            <label className="block text-[var(--ink-muted)] mb-1">目标价 (元)</label>
            <input type="number" step="0.01" className="term-input font-num w-full" value={plTarget} onChange={(e) => setPlTarget(e.target.value)} />
          </div>
          <div className="col-span-2">
            <label className="block text-[var(--ink-muted)] mb-1">数量（0 = 卖全部 / 买按股票池定量）</label>
            <input type="number" step="100" className="term-input font-num w-full" value={plQty} onChange={(e) => setPlQty(e.target.value)} />
          </div>
        </div>
      </Modal>
    </div>
  );
};
