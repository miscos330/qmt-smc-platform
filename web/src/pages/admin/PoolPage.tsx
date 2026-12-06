import React, { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Plus, Save, Download, Upload, Sparkles, Trash2, Play, RefreshCw, RotateCcw, Lock } from 'lucide-react';
import { getJson, postForm, postJson, triggerDownload } from '@/lib/http';
import { cn, fmtTime, todayIso, truthy } from '@/lib/format';
import type { ClientRow, PoolEntry } from '@/lib/types';
import { Badge, Button, Card, EmptyState, Modal, Segmented, Switch, SymbolLink } from '@/components/ui/Primitives';

type SubTab = 'global' | 'client' | 'ai' | 'picks' | 'events' | 'sectors';

interface ImportChange {
  type: 'add' | 'remove' | 'weight';
  symbol: string;
  name?: string;
  oldWeight?: number;
  newWeight?: number;
}

interface DsCallRow {
  ts: number;
  kind: string;
  input?: string;
  model?: string;
  ok: boolean;
  summary?: string;
  raw?: string;
}

export const PoolPage: React.FC = () => {
  const [tab, setTab] = useState<SubTab>('global');
  const [rows, setRows] = useState<PoolEntry[]>([]);
  const [saving, setSaving] = useState(false);
  const [filterQ, setFilterQ] = useState('');
  const fileRef = useRef<HTMLInputElement | null>(null);

  // Add stock modal
  const [addOpen, setAddOpen] = useState(false);
  const [addCode, setAddCode] = useState('');
  const [addRes, setAddRes] = useState<{ ok: boolean; symbol?: string; name?: string; msg?: string } | null>(null);
  const [addEntry, setAddEntry] = useState<Partial<PoolEntry>>({
    weight: 5,
    max_capital_ratio: 20,
    max_position_amount: 0,
    max_risk_ratio: 5,
    auto_tp: false,
    auto_sl: true,
    auto_trail: false,
    trail_ratio: 50,
    auto_t: false,
    t_ratio: 50,
    auto_add: false,
    max_add_count: 3,
    add_mode: 'equal',
    swing_entry: true,
    keep: true,
  });

  // Excel import diff preview
  const [importDlg, setImportDlg] = useState<{
    open: boolean;
    changes: ImportChange[];
    checked: boolean[];
    summary?: { add?: number; remove?: number; weight?: number; unchanged?: number };
    errors?: Array<{ row: number; code?: string; msg: string }>;
  }>({ open: false, changes: [], checked: [] });

  // Client override state
  const [ovClient, setOvClient] = useState('');
  const [ovGlobal, setOvGlobal] = useState<PoolEntry[]>([]);
  const [ovMap, setOvMap] = useState<Record<string, PoolEntry>>({});

  // DeepSeek + Auto Pool Update state
  const [dsCfg, setDsCfg] = useState<Record<string, string | boolean | string[]>>({});
  const [dsKeyInput, setDsKeyInput] = useState('');
  const [scoreCode, setScoreCode] = useState('');
  const [scoring, setScoring] = useState(false);
  const [scoreResult, setScoreResult] = useState<{ code: string; score?: number; has_score?: boolean; raw?: string; ok?: boolean; msg?: string } | null>(null);
  const [logModal, setLogModal] = useState<{ open: boolean; title: string; content: string }>({ open: false, title: '', content: '' });
  const [scanCfg, setScanCfg] = useState({
    auto_scan_enabled: false,
    pool_max_count: 0,
    pool_update_period: 'daily',
    pool_update_time: '15:30',
    pool_entry_ma: true,
    pool_entry_dir_mode: 'choch_pending',
    pool_entry_no_bear: true,
    pool_exit_ma: true,
    pool_exit_bear_mode: 'bos',
  });

  // Picks / Events / Sectors filters
  const [pickDate, setPickDate] = useState('');
  const [pickQ, setPickQ] = useState('');
  const [evtAction, setEvtAction] = useState('');
  const [evtQ, setEvtQ] = useState('');
  const [secFilter, setSecFilter] = useState('');

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
  });

  const { data: poolData = [], refetch: refetchPool } = useQuery({
    queryKey: ['pool'],
    queryFn: () => getJson<PoolEntry[]>('api/web/pool'),
  });

  useEffect(() => {
    const sorted = [...(Array.isArray(poolData) ? poolData : [])].sort((a, b) =>
      String(a.added_at || '').localeCompare(String(b.added_at || '')),
    );
    setRows(sorted);
  }, [poolData]);

  useEffect(() => {
    if (tab === 'client' && !ovClient && clients.length > 0) setOvClient(clients[0].client_id);
  }, [tab, ovClient, clients]);

  useEffect(() => {
    if (tab !== 'client' || !ovClient) return;
    void (async () => {
      const d = await getJson<{ ok: boolean; global?: PoolEntry[]; overrides?: PoolEntry[] }>(
        `api/web/clientpool?clientId=${encodeURIComponent(ovClient)}`,
      ).catch(() => null);
      if (d?.ok) {
        setOvGlobal(d.global || []);
        const m: Record<string, PoolEntry> = {};
        for (const o of d.overrides || []) m[o.symbol] = o;
        setOvMap(m);
      }
    })();
  }, [tab, ovClient]);

  const { data: dsCallsResp, refetch: refetchCalls } = useQuery({
    queryKey: ['ds-calls'],
    queryFn: () => getJson<{ calls?: DsCallRow[] }>('api/web/deepseek/calls?n=50'),
    enabled: tab === 'ai',
  });

  const { data: puStatus, refetch: refetchPu } = useQuery({
    queryKey: ['pool-update-status'],
    queryFn: () =>
      getJson<{
        running?: boolean;
        summary?: string;
        trigger?: string;
        steps?: string[];
        changes?: Array<{ time: string; code: string; name?: string; action: string; reason?: string }>;
      }>('api/web/pool/update/status'),
    enabled: tab === 'ai',
    refetchInterval: (q) => (q.state.data?.running ? 4000 : false),
  });

  useEffect(() => {
    if (tab !== 'ai') return;
    void getJson<Record<string, string | boolean | string[]>>('api/web/deepseek').then(setDsCfg).catch(() => undefined);
    void getJson<Record<string, unknown>>('api/web/settings')
      .then((s) =>
        setScanCfg({
          auto_scan_enabled: Boolean(s.auto_scan_enabled),
          pool_max_count: Number(s.pool_max_count ?? 0),
          pool_update_period: String(s.pool_update_period || 'daily'),
          pool_update_time: String(s.pool_update_time || '15:30'),
          pool_entry_ma: s.pool_entry_ma !== false,
          pool_entry_dir_mode: String(s.pool_entry_dir_mode || 'choch_pending'),
          pool_entry_no_bear: s.pool_entry_no_bear !== false,
          pool_exit_ma: s.pool_exit_ma !== false,
          pool_exit_bear_mode: String(s.pool_exit_bear_mode || 'bos'),
        }),
      )
      .catch(() => undefined);
  }, [tab]);

  const { data: pickDates = [] } = useQuery({
    queryKey: ['pick-dates'],
    queryFn: () => getJson<string[]>('api/web/stockpicks/dates'),
    enabled: tab === 'picks',
  });
  const { data: picks = [] } = useQuery({
    queryKey: ['stockpicks', pickDate, pickQ],
    queryFn: () => {
      const p = new URLSearchParams();
      if (pickDate) p.set('date', pickDate);
      if (pickQ.trim()) p.set('q', pickQ.trim());
      return getJson<Array<Record<string, string>>>(`api/web/stockpicks?${p.toString()}`);
    },
    enabled: tab === 'picks',
  });

  const { data: events = [] } = useQuery({
    queryKey: ['poolevents', evtAction, evtQ],
    queryFn: () => {
      const p = new URLSearchParams();
      if (evtAction) p.set('action', evtAction);
      if (evtQ.trim()) p.set('q', evtQ.trim());
      return getJson<Array<Record<string, unknown>>>(`api/web/poolevents?${p.toString()}`);
    },
    enabled: tab === 'events',
  });

  const { data: sectorsData } = useQuery({
    queryKey: ['sectors', secFilter],
    queryFn: () => getJson<{ sectors?: Array<{ sector: string; stock_count: number }>; stocks?: Array<Record<string, unknown>> }>(`api/web/sectors${secFilter ? `?sector=${encodeURIComponent(secFilter)}` : ''}`),
    enabled: tab === 'sectors',
  });

  const saveGlobalPool = async (nextRows: PoolEntry[] = rows) => {
    setSaving(true);
    try {
      const clean = nextRows.filter((r) => (r.symbol || '').trim().length > 0);
      const d = await postJson<{ count?: number }>('api/web/pool', { stockPool: clean });
      toast.success(`全局股票池已保存（${d.count ?? clean.length} 只），已通知客户端刷新`);
      void refetchPool();
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '保存失败');
    } finally {
      setSaving(false);
    }
  };

  const confirmAdd = async () => {
    let sym = addRes?.ok ? addRes.symbol || '' : '';
    let nm = addRes?.ok ? addRes.name || '' : '';
    if (!sym && addCode.trim()) {
      const d = await getJson<{ ok: boolean; symbol?: string; name?: string; msg?: string }>(
        `api/web/resolvesymbol?code=${encodeURIComponent(addCode.trim())}`,
      ).catch(() => ({ ok: false, msg: '解析失败' }));
      if (!d.ok || !('symbol' in d) || !d.symbol) {
        toast.error(('msg' in d && d.msg) || '无效代码');
        return;
      }
      sym = d.symbol;
      nm = d.name || '';
    }
    if (!sym) {
      toast.error('请输入代码');
      return;
    }
    if (rows.some((r) => r.symbol.toUpperCase() === sym.toUpperCase())) {
      toast.warning(`${sym} 已在股票池中`);
      return;
    }
    const r = Number(addEntry.max_capital_ratio) || 0;
    const next: PoolEntry = {
      symbol: sym,
      name: nm,
      weight: Math.max(0, Math.min(9, Number(addEntry.weight ?? 5))),
      max_capital_ratio: r,
      max_position_amount: r !== 0 ? 0 : Number(addEntry.max_position_amount) || 0,
      max_risk_ratio: Number(addEntry.max_risk_ratio) || 0,
      auto_tp: Boolean(addEntry.auto_tp),
      auto_sl: Boolean(addEntry.auto_sl),
      auto_trail: Boolean(addEntry.auto_trail),
      trail_ratio: Number(addEntry.trail_ratio ?? 50),
      auto_t: Boolean(addEntry.auto_t),
      t_ratio: Number(addEntry.t_ratio ?? 50),
      auto_add: Boolean(addEntry.auto_add),
      max_add_count: Number(addEntry.max_add_count ?? 3),
      add_mode: addEntry.add_mode || 'equal',
      swing_entry: addEntry.swing_entry !== false,
      keep: Boolean(addEntry.keep),
      added_at: todayIso(),
    };
    const merged = [...rows, next];
    setRows(merged);
    setAddOpen(false);
    setAddCode('');
    setAddRes(null);
    await saveGlobalPool(merged);
  };

  const handleImportFile = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const f = e.target.files?.[0];
    e.target.value = '';
    if (!f) return;
    const fd = new FormData();
    fd.append('file', f);
    try {
      const d = await postForm<{
        ok: boolean;
        msg?: string;
        changes?: ImportChange[];
        summary?: { add?: number; remove?: number; weight?: number; unchanged?: number };
        errors?: Array<{ row: number; code?: string; msg: string }>;
      }>('api/web/pool/import/preview', fd);
      if (!d.ok) {
        toast.error(d.msg || '解析失败');
        return;
      }
      const ch = d.changes || [];
      if (ch.length === 0) {
        toast.info('Excel 与当前股票池完全一致，无变动');
        return;
      }
      setImportDlg({ open: true, changes: ch, checked: ch.map(() => true), summary: d.summary, errors: d.errors });
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '导入预览失败');
    }
  };

  const applyImport = async () => {
    const sel = importDlg.changes.filter((_, i) => importDlg.checked[i]);
    if (sel.length === 0) {
      toast.warning('未勾选任何变动');
      return;
    }
    try {
      const d = await postJson<{ ok: boolean; added?: number; removed?: number; weighted?: number; msg?: string }>(
        'api/web/pool/import/apply',
        { changes: sel },
      );
      if (d.ok) {
        toast.success(`已应用：新增 ${d.added ?? 0} · 移除 ${d.removed ?? 0} · 改权重 ${d.weighted ?? 0}`);
        setImportDlg({ open: false, changes: [], checked: [] });
        void refetchPool();
      } else toast.error(d.msg || '应用失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '应用失败');
    }
  };

  const visibleRows = filterQ.trim()
    ? rows.filter(
        (r) =>
          r.symbol.toLowerCase().includes(filterQ.trim().toLowerCase()) ||
          (r.name || '').toLowerCase().includes(filterQ.trim().toLowerCase()) ||
          (r.sector || '').toLowerCase().includes(filterQ.trim().toLowerCase()),
      )
    : rows;

  const updateRow = (sym: string, patch: Partial<PoolEntry>) =>
    setRows((list) => list.map((r) => (r.symbol === sym ? { ...r, ...patch } : r)));

  const saveDs = async () => {
    try {
      const r = await postJson<{ ok: boolean; msg?: string }>('api/web/deepseek', {
        api_key: dsKeyInput.trim(),
        base_url: String(dsCfg.base_url || ''),
        model: String(dsCfg.model || ''),
        web_search: dsCfg.web_search ? 'true' : 'false',
        deep_thinking: dsCfg.deep_thinking !== false ? 'true' : 'false',
        temperature: String(dsCfg.temperature || '0.3'),
        timeout_sec: String(dsCfg.timeout_sec || '120'),
        extra_body: String(dsCfg.extra_body || ''),
        mode: String(dsCfg.mode || 'api'),
        cli_dir: String(dsCfg.cli_dir || ''),
        cli_timeout_sec: String(dsCfg.cli_timeout_sec || '600'),
        cli_discover_prompt: String(dsCfg.cli_discover_prompt || ''),
        cli_cull_prompt: String(dsCfg.cli_cull_prompt || ''),
      });
      if (r.ok) {
        toast.success('DeepSeek 配置已保存');
        setDsKeyInput('');
      } else toast.error(r.msg || '保存失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '保存失败');
    }
  };

  const runScore = async () => {
    if (!scoreCode.trim()) return;
    setScoring(true);
    setScoreResult(null);
    try {
      const r = await postJson<{ ok: boolean; code?: string; score?: number; has_score?: boolean; raw?: string; msg?: string }>(
        `api/web/deepseek/score?code=${encodeURIComponent(scoreCode.trim())}`,
      );
      setScoreResult({ ...r, code: r.code || scoreCode.trim().toUpperCase() });
      void refetchCalls();
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '打分失败');
    } finally {
      setScoring(false);
    }
  };

  const evtLabel: Record<string, string> = {
    add: '入池',
    remove: '出池',
    cull: '池满淘汰',
    manual_add: '人工添加',
    manual_remove: '人工移除',
    weight_change: '权重修改',
  };

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">股票池与 AI 选股中心</h2>
          <p className="text-xs text-[var(--ink-faint)]">全局池成员、单客户覆盖、DeepSeek 选股打分、收盘自动更新与板块库</p>
        </div>
        <Segmented
          value={tab}
          onChange={setTab}
          size="xs"
          options={[
            { value: 'global', label: `全局池 (${rows.length})` },
            { value: 'client', label: '客户覆盖' },
            { value: 'ai', label: 'AI 选股与规则' },
            { value: 'picks', label: '选股历史' },
            { value: 'events', label: '增删日志' },
            { value: 'sectors', label: '板块库' },
          ]}
        />
      </div>

      {/* Global Pool */}
      {tab === 'global' && (
        <Card
          actions={
            <>
              <input
                className="term-input w-44"
                placeholder="筛选代码/名称/板块"
                value={filterQ}
                onChange={(e) => setFilterQ(e.target.value)}
              />
              <input ref={fileRef} type="file" accept=".xlsx,.xls,.csv" className="hidden" onChange={(e) => void handleImportFile(e)} />
              <Button size="xs" variant="ghost" onClick={() => fileRef.current?.click()}>
                <Upload className="w-3.5 h-3.5" /> 导入 Excel
              </Button>
              <Button size="xs" variant="ghost" onClick={() => triggerDownload('api/web/pool/export')}>
                <Download className="w-3.5 h-3.5" /> 导出
              </Button>
              <Button size="xs" variant="primary" onClick={() => setAddOpen(true)}>
                <Plus className="w-3.5 h-3.5" /> 添加标的
              </Button>
              <Button size="xs" variant="accent" loading={saving} onClick={() => void saveGlobalPool()}>
                <Save className="w-3.5 h-3.5" /> 保存全局池
              </Button>
            </>
          }
          noPad
        >
          <div className="overflow-x-auto max-h-[66vh]">
            <table className="term-table">
              <thead>
                <tr>
                  <th>标的</th>
                  <th className="text-center">权</th>
                  <th>板块</th>
                  <th className="text-right">热</th>
                  <th className="text-right">仓位%</th>
                  <th className="text-right">上限(元)</th>
                  <th className="text-right">风险%</th>
                  <th className="text-center">止盈</th>
                  <th className="text-center">止损</th>
                  <th className="text-center">移动</th>
                  <th className="text-center">做T</th>
                  <th className="text-center">加仓</th>
                  <th className="text-center">摆动</th>
                  <th className="text-center">锁定</th>
                  <th>入池日</th>
                  <th></th>
                </tr>
              </thead>
              <tbody>
                {visibleRows.map((e) => (
                  <tr key={e.symbol}>
                    <td><SymbolLink symbol={e.symbol} name={e.name} /></td>
                    <td className="text-center">
                      <input type="number" min={0} max={9} className="term-input font-num w-11 text-center py-0.5 px-1" value={e.weight ?? 5} onChange={(ev) => updateRow(e.symbol, { weight: Number(ev.target.value) })} />
                    </td>
                    <td className="text-xs text-[var(--ink-muted)] max-w-[90px] truncate" title={e.sector || ''}>{e.sector || '—'}</td>
                    <td className="text-right font-num text-xs text-[var(--ink-faint)]">{e.heat || 0}</td>
                    <td className="text-right">
                      <input type="number" className="term-input font-num w-14 text-right py-0.5 px-1" value={e.max_capital_ratio ?? 0} onChange={(ev) => { const v = Number(ev.target.value) || 0; updateRow(e.symbol, { max_capital_ratio: v, max_position_amount: v > 0 ? 0 : e.max_position_amount }); }} />
                    </td>
                    <td className="text-right">
                      <input type="number" className="term-input font-num w-20 text-right py-0.5 px-1" value={e.max_position_amount ?? 0} onChange={(ev) => { const v = Number(ev.target.value) || 0; updateRow(e.symbol, { max_position_amount: v, max_capital_ratio: v > 0 ? 0 : e.max_capital_ratio }); }} />
                    </td>
                    <td className="text-right">
                      <input type="number" className="term-input font-num w-12 text-right py-0.5 px-1" value={e.max_risk_ratio ?? 0} onChange={(ev) => updateRow(e.symbol, { max_risk_ratio: Number(ev.target.value) || 0 })} />
                    </td>
                    <td className="text-center"><input type="checkbox" checked={truthy(e.auto_tp)} onChange={(ev) => updateRow(e.symbol, { auto_tp: ev.target.checked })} /></td>
                    <td className="text-center"><input type="checkbox" checked={truthy(e.auto_sl)} onChange={(ev) => updateRow(e.symbol, { auto_sl: ev.target.checked })} /></td>
                    <td className="text-center"><input type="checkbox" checked={truthy(e.auto_trail)} onChange={(ev) => updateRow(e.symbol, { auto_trail: ev.target.checked })} /></td>
                    <td className="text-center"><input type="checkbox" checked={truthy(e.auto_t)} onChange={(ev) => updateRow(e.symbol, { auto_t: ev.target.checked })} /></td>
                    <td className="text-center"><input type="checkbox" checked={truthy(e.auto_add)} onChange={(ev) => updateRow(e.symbol, { auto_add: ev.target.checked })} /></td>
                    <td className="text-center"><input type="checkbox" checked={e.swing_entry !== false} onChange={(ev) => updateRow(e.symbol, { swing_entry: ev.target.checked })} /></td>
                    <td className="text-center"><input type="checkbox" checked={truthy(e.keep)} onChange={(ev) => updateRow(e.symbol, { keep: ev.target.checked })} /></td>
                    <td className="font-num text-[11px] text-[var(--ink-faint)] whitespace-nowrap">{e.added_at || '—'}</td>
                    <td>
                      <button type="button" onClick={() => setRows((l) => l.filter((x) => x.symbol !== e.symbol))} className="p-1 text-[var(--ink-faint)] hover:text-[var(--up)] cursor-pointer" title="移除">
                        <Trash2 className="w-3.5 h-3.5" />
                      </button>
                    </td>
                  </tr>
                ))}
                {visibleRows.length === 0 && (
                  <tr>
                    <td colSpan={16}><EmptyState text="股票池为空" /></td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        </Card>
      )}

      {/* Per-Client Override */}
      {tab === 'client' && (
        <Card
          title={`单客户参数覆盖（自定义 ${Object.keys(ovMap).length} / ${ovGlobal.length} 只）`}
          actions={
            <>
              <select className="term-select min-w-[200px]" value={ovClient} onChange={(e) => setOvClient(e.target.value)}>
                {clients.map((c) => <option key={c.client_id} value={c.client_id}>{c.name || c.account} ({c.account})</option>)}
              </select>
              <Button
                size="xs"
                variant="ghost"
                onClick={async () => {
                  if (!ovClient) return;
                  await postJson('api/web/clientpool', { clientId: ovClient, override: [] });
                  setOvMap({});
                  toast.success('已还原为全部跟随全局池');
                }}
              >
                <RotateCcw className="w-3.5 h-3.5" /> 全部还原
              </Button>
              <Button
                size="xs"
                variant="accent"
                onClick={async () => {
                  if (!ovClient) return;
                  const r = await postJson<{ config_version?: number }>('api/web/clientpool', {
                    clientId: ovClient,
                    override: Object.values(ovMap),
                  });
                  toast.success(`已保存覆盖 v${r.config_version ?? '?'}`);
                }}
              >
                <Save className="w-3.5 h-3.5" /> 保存覆盖
              </Button>
            </>
          }
          noPad
        >
          <div className="overflow-x-auto max-h-[60vh]">
            <table className="term-table">
              <thead>
                <tr>
                  <th>标的</th>
                  <th className="text-center">自定义</th>
                  <th className="text-right">仓位%</th>
                  <th className="text-right">上限(元)</th>
                  <th className="text-center">止盈</th>
                  <th className="text-center">止损</th>
                  <th className="text-center">移动</th>
                  <th className="text-center">做T</th>
                  <th className="text-center">加仓</th>
                  <th className="text-center">摆动</th>
                </tr>
              </thead>
              <tbody>
                {ovGlobal.map((g) => {
                  const custom = Boolean(ovMap[g.symbol]);
                  const e = ovMap[g.symbol] || g;
                  const patch = (p: Partial<PoolEntry>) => setOvMap((m) => ({ ...m, [g.symbol]: { ...e, ...p } }));
                  return (
                    <tr key={g.symbol} className={cn(custom && 'bg-[var(--accent-bg)]/50')}>
                      <td><SymbolLink symbol={g.symbol} name={g.name} clientId={ovClient} /></td>
                      <td className="text-center">
                        <input
                          type="checkbox"
                          checked={custom}
                          onChange={(ev) => {
                            if (ev.target.checked) setOvMap((m) => ({ ...m, [g.symbol]: { ...g } }));
                            else setOvMap((m) => { const n = { ...m }; delete n[g.symbol]; return n; });
                          }}
                        />
                      </td>
                      <td className="text-right"><input type="number" className="term-input font-num w-14 text-right py-0.5 px-1" value={e.max_capital_ratio ?? 0} onChange={(ev) => patch({ max_capital_ratio: Number(ev.target.value) || 0 })} /></td>
                      <td className="text-right"><input type="number" className="term-input font-num w-20 text-right py-0.5 px-1" value={e.max_position_amount ?? 0} onChange={(ev) => patch({ max_position_amount: Number(ev.target.value) || 0 })} /></td>
                      <td className="text-center"><input type="checkbox" checked={truthy(e.auto_tp)} onChange={(ev) => patch({ auto_tp: ev.target.checked })} /></td>
                      <td className="text-center"><input type="checkbox" checked={truthy(e.auto_sl)} onChange={(ev) => patch({ auto_sl: ev.target.checked })} /></td>
                      <td className="text-center"><input type="checkbox" checked={truthy(e.auto_trail)} onChange={(ev) => patch({ auto_trail: ev.target.checked })} /></td>
                      <td className="text-center"><input type="checkbox" checked={truthy(e.auto_t)} onChange={(ev) => patch({ auto_t: ev.target.checked })} /></td>
                      <td className="text-center"><input type="checkbox" checked={truthy(e.auto_add)} onChange={(ev) => patch({ auto_add: ev.target.checked })} /></td>
                      <td className="text-center"><input type="checkbox" checked={e.swing_entry !== false} onChange={(ev) => patch({ swing_entry: ev.target.checked })} /></td>
                    </tr>
                  );
                })}
                {ovGlobal.length === 0 && <tr><td colSpan={10}><EmptyState text="无全局池成员" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>
      )}

      {/* AI & Auto Pool Update */}
      {tab === 'ai' && (
        <div className="space-y-4">
          <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
            <Card
              title={<span className="inline-flex items-center gap-1.5"><Sparkles className="w-4 h-4 text-[var(--accent)]" /> DeepSeek API 与 CLI 配置</span>}
              actions={<Button size="xs" variant="accent" onClick={() => void saveDs()}><Save className="w-3.5 h-3.5" /> 保存配置</Button>}
            >
              <div className="space-y-2.5 text-xs">
                <div>
                  <label className="block text-[var(--ink-muted)] mb-1">API Key（留空=不修改）</label>
                  <input type="password" className="term-input w-full font-num" placeholder={dsCfg.has_key ? `已设置 ${String(dsCfg.api_key_masked || '')}` : '未设置（也可使用环境变量 DEEPSEEK_API_KEY）'} value={dsKeyInput} onChange={(e) => setDsKeyInput(e.target.value)} />
                </div>
                <div className="grid grid-cols-2 gap-2.5">
                  <div>
                    <label className="block text-[var(--ink-muted)] mb-1">Base URL</label>
                    <input className="term-input w-full font-num" value={String(dsCfg.base_url || '')} onChange={(e) => setDsCfg({ ...dsCfg, base_url: e.target.value })} />
                  </div>
                  <div>
                    <label className="block text-[var(--ink-muted)] mb-1">模型</label>
                    <select className="term-select w-full font-num" value={String(dsCfg.model || '')} onChange={(e) => setDsCfg({ ...dsCfg, model: e.target.value })}>
                      {((Array.isArray(dsCfg.models) ? dsCfg.models : [String(dsCfg.model || 'deepseek-reasoner')]) as string[]).map((m) => (
                        <option key={m} value={m}>{m}</option>
                      ))}
                    </select>
                  </div>
                </div>
                <div className="grid grid-cols-3 gap-2.5 items-end">
                  <div>
                    <label className="block text-[var(--ink-muted)] mb-1">调用模式</label>
                    <select className="term-select w-full" value={String(dsCfg.mode || 'api')} onChange={(e) => setDsCfg({ ...dsCfg, mode: e.target.value })}>
                      <option value="api">API 直连</option>
                      <option value="cli">CLI 联网</option>
                    </select>
                  </div>
                  <div>
                    <label className="block text-[var(--ink-muted)] mb-1">温度 / 超时(s)</label>
                    <div className="flex gap-1">
                      <input className="term-input font-num w-1/2" value={String(dsCfg.temperature || '0.3')} onChange={(e) => setDsCfg({ ...dsCfg, temperature: e.target.value })} />
                      <input className="term-input font-num w-1/2" value={String(dsCfg.timeout_sec || '120')} onChange={(e) => setDsCfg({ ...dsCfg, timeout_sec: e.target.value })} />
                    </div>
                  </div>
                  <div className="pb-1.5">
                    <Switch checked={dsCfg.deep_thinking !== false} onChange={(v) => setDsCfg({ ...dsCfg, deep_thinking: v })} label="深度思考" />
                  </div>
                </div>
                {dsCfg.mode === 'cli' && (
                  <div className="p-2.5 rounded-lg bg-[var(--bg)] border border-[var(--border)] space-y-2">
                    <div className="flex items-center gap-1.5 text-[11px] text-[var(--warn)]">
                      <Lock className="w-3.5 h-3.5" /> 安全策略：命令模板仅限本机 appsettings.json 配置，Web 端只读
                    </div>
                    <textarea readOnly disabled rows={2} className="term-textarea w-full font-num text-[11px]" value={String(dsCfg.cli_command || '')} placeholder="XbyFund:CliCommandTemplate (EnableCliRunner=false 默认关闭)" />
                  </div>
                )}
                <div className="pt-2 border-t border-[var(--border)] flex items-center gap-2">
                  <input className="term-input font-num w-36" placeholder="单股打分 600519" value={scoreCode} onChange={(e) => setScoreCode(e.target.value)} />
                  <Button size="xs" variant="primary" loading={scoring} onClick={() => void runScore()}>DeepSeek 打分</Button>
                  {scoreResult && (
                    <div className="flex items-center gap-2 text-xs">
                      <span className="font-num font-bold text-[var(--accent)]">
                        {scoreResult.has_score ? `${scoreResult.score} / 10` : scoreResult.msg || '无分'}
                      </span>
                      {scoreResult.raw && (
                        <Button size="xs" variant="ghost" onClick={() => setLogModal({ open: true, title: `${scoreResult.code} 完整回复`, content: scoreResult.raw || '' })}>
                          看原文
                        </Button>
                      )}
                      {scoreResult.has_score && (scoreResult.score || 0) > 6 && (
                        <Button
                          size="xs"
                          variant="accent"
                          onClick={async () => {
                            const r = await postJson<{ ok: boolean; msg?: string }>(`api/web/pool/add?code=${encodeURIComponent(scoreResult.code)}`);
                            if (r.ok) { toast.success(`已加入 ${scoreResult.code}`); void refetchPool(); }
                            else toast.error(r.msg || '加入失败');
                          }}
                        >
                          加入池
                        </Button>
                      )}
                    </div>
                  )}
                </div>
              </div>
            </Card>

            <Card
              title="收盘后自动更新股票池"
              actions={
                <Button
                  size="xs"
                  variant="primary"
                  onClick={async () => {
                    const r = await postJson<{ started?: boolean; msg?: string }>('api/web/pool/update/run');
                    if (r.started) { toast.success('已启动整套更新'); void refetchPu(); }
                    else toast.error(r.msg || '启动失败');
                  }}
                >
                  <Play className="w-3.5 h-3.5" /> 立即执行
                </Button>
              }
            >
              <div className="space-y-3 text-xs">
                <div className="flex items-center gap-2 flex-wrap">
                  <Switch checked={scanCfg.auto_scan_enabled} onChange={(v) => setScanCfg({ ...scanCfg, auto_scan_enabled: v })} label="启用" />
                  <select className="term-select" value={scanCfg.pool_update_period} onChange={(e) => setScanCfg({ ...scanCfg, pool_update_period: e.target.value })}>
                    <option value="daily">每日</option>
                    <option value="weekly">每周(周五)</option>
                    <option value="monthly">每月(月末)</option>
                    <option value="off">关闭</option>
                  </select>
                  <input className="term-input font-num w-20" value={scanCfg.pool_update_time} onChange={(e) => setScanCfg({ ...scanCfg, pool_update_time: e.target.value })} />
                  <span className="text-muted">上限</span>
                  <input type="number" className="term-input font-num w-16" value={scanCfg.pool_max_count} onChange={(e) => setScanCfg({ ...scanCfg, pool_max_count: Number(e.target.value) || 0 })} />
                  <Button
                    size="xs"
                    variant="ghost"
                    onClick={async () => {
                      await postJson('api/web/settings/scan', {
                        autoScanEnabled: scanCfg.auto_scan_enabled,
                        poolMaxCount: scanCfg.pool_max_count,
                        poolUpdatePeriod: scanCfg.pool_update_period,
                        poolUpdateTime: scanCfg.pool_update_time,
                      });
                      toast.success('调度设置已保存');
                    }}
                  >
                    保存调度
                  </Button>
                </div>

                <div className="p-2.5 rounded-lg bg-[var(--bg)] border border-[var(--border)] space-y-2">
                  <div className="flex items-center gap-2 flex-wrap">
                    <b className="w-16">入池(AND)</b>
                    <Switch checked={scanCfg.pool_entry_ma} onChange={(v) => setScanCfg({ ...scanCfg, pool_entry_ma: v })} label="D1 MA5>MA200" />
                    <select className="term-select text-xs" value={scanCfg.pool_entry_dir_mode} onChange={(e) => setScanCfg({ ...scanCfg, pool_entry_dir_mode: e.target.value })}>
                      <option value="off">不限结构</option>
                      <option value="choch_or_bos">牛CHoCH或BOS</option>
                      <option value="choch_pending">牛CHoCH未BOS</option>
                    </select>
                    <Switch checked={scanCfg.pool_entry_no_bear} onChange={(v) => setScanCfg({ ...scanCfg, pool_entry_no_bear: v })} label="无熊结构" />
                  </div>
                  <div className="flex items-center gap-2 flex-wrap">
                    <b className="w-16">出池(OR)</b>
                    <Switch checked={scanCfg.pool_exit_ma} onChange={(v) => setScanCfg({ ...scanCfg, pool_exit_ma: v })} label="D1 MA5<MA200" />
                    <select className="term-select text-xs" value={scanCfg.pool_exit_bear_mode} onChange={(e) => setScanCfg({ ...scanCfg, pool_exit_bear_mode: e.target.value })}>
                      <option value="off">不启用</option>
                      <option value="choch">熊CHoCH</option>
                      <option value="bos">熊BOS</option>
                    </select>
                    <Button
                      size="xs"
                      variant="accent"
                      onClick={async () => {
                        await postJson('api/web/settings/poolrules', {
                          entryMa: scanCfg.pool_entry_ma,
                          entryDirMode: scanCfg.pool_entry_dir_mode,
                          entryNoBear: scanCfg.pool_entry_no_bear,
                          exitMa: scanCfg.pool_exit_ma,
                          exitBearMode: scanCfg.pool_exit_bear_mode,
                        });
                        toast.success('入池/出池规则已保存');
                      }}
                    >
                      保存规则
                    </Button>
                  </div>
                </div>

                {puStatus && (
                  <div className="text-[11.5px] space-y-1">
                    <div className="flex items-center justify-between text-[var(--ink-muted)]">
                      <span>{puStatus.running ? '⏳ 运行中 · ' : ''}{puStatus.summary || '空闲'}</span>
                      <button type="button" onClick={() => void refetchPu()} className="text-[var(--info)] cursor-pointer"><RefreshCw className="w-3 h-3" /></button>
                    </div>
                    {(puStatus.changes || []).length > 0 && (
                      <div className="max-h-28 overflow-y-auto bg-[var(--bg)] border border-[var(--border)] rounded p-2 font-num space-y-0.5">
                        {puStatus.changes!.map((c, i) => (
                          <div key={i}>
                            <span className="text-faint">{c.time}</span>{' '}
                            <b className={c.action === 'add' ? 'text-up' : 'text-down'}>{c.action === 'add' ? '＋' : '－'}{c.name || c.code}({c.code})</b>{' '}
                            <span className="text-muted">{c.reason || ''}</span>
                          </div>
                        ))}
                      </div>
                    )}
                  </div>
                )}
              </div>
            </Card>
          </div>

          <Card
            title="DeepSeek 调用记录（内存保留）"
            actions={<Button size="xs" variant="ghost" onClick={() => void refetchCalls()}><RefreshCw className="w-3.5 h-3.5" /></Button>}
            noPad
          >
            <div className="overflow-x-auto">
              <table className="term-table">
                <thead>
                  <tr><th>时间</th><th>类型</th><th>入参</th><th>模型</th><th>结果</th><th>摘要</th><th className="text-right">原文</th></tr>
                </thead>
                <tbody>
                  {(dsCallsResp?.calls || []).map((c, i) => (
                    <tr key={i}>
                      <td className="font-num text-xs text-muted">{fmtTime(c.ts)}</td>
                      <td className="text-xs">{c.kind}</td>
                      <td className="font-num text-xs">{c.input || '—'}</td>
                      <td className="font-num text-xs text-muted">{c.model || '—'}</td>
                      <td><Badge tone={c.ok ? 'down' : 'up'}>{c.ok ? '成功' : '失败'}</Badge></td>
                      <td className="text-xs text-muted max-w-[300px] truncate">{c.summary || ''}</td>
                      <td className="text-right">
                        <Button size="xs" variant="ghost" onClick={() => setLogModal({ open: true, title: `${c.kind} · ${c.input || ''} 完整回复`, content: c.raw || '(无)' })}>
                          查看
                        </Button>
                      </td>
                    </tr>
                  ))}
                  {!(dsCallsResp?.calls?.length) && <tr><td colSpan={7}><EmptyState text="暂无 AI 调用记录" /></td></tr>}
                </tbody>
              </table>
            </div>
          </Card>
        </div>
      )}

      {/* Stock Picks History */}
      {tab === 'picks' && (
        <Card
          actions={
            <>
              <select className="term-select" value={pickDate} onChange={(e) => setPickDate(e.target.value)}>
                <option value="">全部日期</option>
                {pickDates.map((d) => <option key={d} value={d}>{d}</option>)}
              </select>
              <input className="term-input w-44" placeholder="搜代码/名称/概念" value={pickQ} onChange={(e) => setPickQ(e.target.value)} />
            </>
          }
          noPad
        >
          <div className="overflow-x-auto max-h-[62vh]">
            <table className="term-table">
              <thead><tr><th>日期</th><th>标的</th><th>板块</th><th>概念</th><th>入选理由</th><th>模型</th></tr></thead>
              <tbody>
                {picks.map((o, i) => (
                  <tr key={i}>
                    <td className="font-num text-xs text-muted whitespace-nowrap">{o.discovery_date}</td>
                    <td><SymbolLink symbol={o.stock_code} name={o.stock_name} /></td>
                    <td className="text-xs">{o.board || '—'}</td>
                    <td className="text-xs text-muted">{o.concept || '—'}</td>
                    <td className="text-xs max-w-[420px] whitespace-normal leading-relaxed">{o.reason || ''}</td>
                    <td className="font-num text-[11px] text-faint">{o.model || ''}</td>
                  </tr>
                ))}
                {picks.length === 0 && <tr><td colSpan={6}><EmptyState text="暂无选股历史" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>
      )}

      {/* Pool Change Events */}
      {tab === 'events' && (
        <Card
          actions={
            <>
              <select className="term-select" value={evtAction} onChange={(e) => setEvtAction(e.target.value)}>
                <option value="">全部动作</option>
                {Object.entries(evtLabel).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
              </select>
              <input className="term-input w-40" placeholder="代码/名称" value={evtQ} onChange={(e) => setEvtQ(e.target.value)} />
            </>
          }
          noPad
        >
          <div className="overflow-x-auto max-h-[62vh]">
            <table className="term-table">
              <thead><tr><th>时间</th><th>动作</th><th>标的</th><th>原因</th><th>来源</th></tr></thead>
              <tbody>
                {events.map((o, i) => {
                  const a = String(o.action || '');
                  const tone = a === 'weight_change' ? 'warn' : a === 'add' || a === 'manual_add' ? 'up' : 'down';
                  return (
                    <tr key={i}>
                      <td className="font-num text-xs text-muted whitespace-nowrap">{fmtTime(Number(o.created_at || 0))}</td>
                      <td><Badge tone={tone}>{evtLabel[a] || a}</Badge></td>
                      <td><SymbolLink symbol={String(o.symbol || '')} name={String(o.name || '')} /></td>
                      <td className="text-xs max-w-[400px] whitespace-normal">{String(o.reason || '')}</td>
                      <td className="text-xs text-faint">{String(o.source || '')}</td>
                    </tr>
                  );
                })}
                {events.length === 0 && <tr><td colSpan={5}><EmptyState text="暂无池变动日志" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>
      )}

      {/* Sector Library */}
      {tab === 'sectors' && (
        <Card
          actions={
            <select className="term-select min-w-[200px]" value={secFilter} onChange={(e) => setSecFilter(e.target.value)}>
              <option value="">全部板块</option>
              {(sectorsData?.sectors || []).map((s) => (
                <option key={s.sector} value={s.sector}>{s.sector} ({s.stock_count})</option>
              ))}
            </select>
          }
          noPad
        >
          <div className="overflow-x-auto max-h-[62vh]">
            <table className="term-table">
              <thead><tr><th>板块</th><th>标的</th><th>来源</th><th className="text-center">龙头</th><th className="text-right">命中次数</th><th>首次/最近</th></tr></thead>
              <tbody>
                {(sectorsData?.stocks || []).map((o, i) => (
                  <tr key={i}>
                    <td className="font-medium text-xs">{String(o.sector || '')}</td>
                    <td><SymbolLink symbol={String(o.stock_code || '')} name={String(o.stock_name || '')} /></td>
                    <td className="text-xs text-muted">{o.source === 'potential' ? '潜在扫描' : '每日选股'}</td>
                    <td className="text-center text-[var(--accent)]">{truthy(o.is_rep) ? '★' : ''}</td>
                    <td className="text-right font-num">{Number(o.hit_count || 1)}</td>
                    <td className="font-num text-xs text-faint">{String(o.first_date || '')} → {String(o.last_date || '')}</td>
                  </tr>
                ))}
                {!(sectorsData?.stocks?.length) && <tr><td colSpan={6}><EmptyState text="暂无板块数据" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>
      )}

      {/* Add Stock Modal */}
      <Modal
        open={addOpen}
        onClose={() => setAddOpen(false)}
        title="添加股票到全局池"
        footer={
          <>
            <Button variant="ghost" onClick={() => setAddOpen(false)}>取消</Button>
            <Button variant="accent" onClick={() => void confirmAdd()}>确认添加并保存</Button>
          </>
        }
      >
        <div className="grid grid-cols-2 gap-3 text-xs">
          <div className="col-span-2">
            <label className="block text-muted mb-1">代码</label>
            <div className="flex gap-2">
              <input
                className="term-input font-num flex-1"
                placeholder="如 600519 或 688981"
                value={addCode}
                onChange={(e) => setAddCode(e.target.value)}
                onBlur={async () => {
                  if (!addCode.trim()) return;
                  const d = await getJson<{ ok: boolean; symbol?: string; name?: string; msg?: string }>(`api/web/resolvesymbol?code=${encodeURIComponent(addCode.trim())}`).catch(() => ({ ok: false, msg: '失败' }));
                  setAddRes(d);
                }}
              />
            </div>
            {addRes && <div className={cn('mt-1', addRes.ok ? 'text-up' : 'text-warn')}>{addRes.ok ? `✓ ${addRes.name} (${addRes.symbol})` : `✗ ${addRes.msg}`}</div>}
          </div>
          <div><label className="block text-muted mb-1">权重 (0–9)</label><input type="number" min={0} max={9} className="term-input font-num w-full" value={addEntry.weight ?? 5} onChange={(e) => setAddEntry({ ...addEntry, weight: Number(e.target.value) })} /></div>
          <div><label className="block text-muted mb-1">最大仓位 (%)</label><input type="number" className="term-input font-num w-full" value={addEntry.max_capital_ratio ?? 20} onChange={(e) => setAddEntry({ ...addEntry, max_capital_ratio: Number(e.target.value) })} /></div>
          <div><label className="block text-muted mb-1">最大风险 (%)</label><input type="number" className="term-input font-num w-full" value={addEntry.max_risk_ratio ?? 5} onChange={(e) => setAddEntry({ ...addEntry, max_risk_ratio: Number(e.target.value) })} /></div>
          <div><label className="block text-muted mb-1">加仓方式</label><select className="term-select w-full" value={addEntry.add_mode || 'equal'} onChange={(e) => setAddEntry({ ...addEntry, add_mode: e.target.value as 'shrink' | 'equal' | 'grow' })}><option value="shrink">缩量</option><option value="equal">等量</option><option value="grow">增量</option></select></div>
          <div className="col-span-2 flex flex-wrap gap-4 pt-1">
            <Switch checked={Boolean(addEntry.auto_sl)} onChange={(v) => setAddEntry({ ...addEntry, auto_sl: v })} label="自动止损" />
            <Switch checked={Boolean(addEntry.auto_tp)} onChange={(v) => setAddEntry({ ...addEntry, auto_tp: v })} label="自动止盈" />
            <Switch checked={Boolean(addEntry.auto_trail)} onChange={(v) => setAddEntry({ ...addEntry, auto_trail: v })} label="移动止损" />
            <Switch checked={Boolean(addEntry.auto_t)} onChange={(v) => setAddEntry({ ...addEntry, auto_t: v })} label="自动做T" />
            <Switch checked={Boolean(addEntry.auto_add)} onChange={(v) => setAddEntry({ ...addEntry, auto_add: v })} label="允许加仓" />
            <Switch checked={Boolean(addEntry.keep)} onChange={(v) => setAddEntry({ ...addEntry, keep: v })} label="人工锁定(keep)" />
          </div>
        </div>
      </Modal>

      {/* Excel Import Preview Modal */}
      <Modal
        open={importDlg.open}
        onClose={() => setImportDlg({ open: false, changes: [], checked: [] })}
        title="导入股票池 Excel — 变动对比"
        subtitle={`新增 ${importDlg.summary?.add ?? 0} · 移除 ${importDlg.summary?.remove ?? 0} · 改权重 ${importDlg.summary?.weight ?? 0}（未变 ${importDlg.summary?.unchanged ?? 0}）`}
        widthClass="max-w-[660px]"
        footer={
          <>
            <Button variant="ghost" onClick={() => setImportDlg({ open: false, changes: [], checked: [] })}>取消</Button>
            <Button variant="accent" onClick={() => void applyImport()}>应用所选变动</Button>
          </>
        }
      >
        <div className="space-y-2">
          <div className="flex gap-2">
            <Button size="xs" variant="ghost" onClick={() => setImportDlg((d) => ({ ...d, checked: d.changes.map(() => true) }))}>全选</Button>
            <Button size="xs" variant="ghost" onClick={() => setImportDlg((d) => ({ ...d, checked: d.changes.map(() => false) }))}>全不选</Button>
          </div>
          <div className="max-h-[48vh] overflow-auto border border-[var(--border)] rounded-lg">
            <table className="term-table">
              <thead><tr><th className="w-10 text-center">选</th><th>类型</th><th>代码</th><th>名称</th><th className="text-center">权重</th></tr></thead>
              <tbody>
                {importDlg.changes.map((c, i) => (
                  <tr key={i}>
                    <td className="text-center">
                      <input type="checkbox" checked={Boolean(importDlg.checked[i])} onChange={(e) => setImportDlg((d) => { const next = [...d.checked]; next[i] = e.target.checked; return { ...d, checked: next }; })} />
                    </td>
                    <td><Badge tone={c.type === 'add' ? 'up' : c.type === 'remove' ? 'down' : 'warn'}>{c.type === 'add' ? '新增' : c.type === 'remove' ? '移除' : '改权重'}</Badge></td>
                    <td className="font-num">{c.symbol}</td>
                    <td>{c.name || ''}</td>
                    <td className="text-center font-num">{c.type === 'weight' ? `${c.oldWeight} → ${c.newWeight}` : c.newWeight ?? c.oldWeight}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      </Modal>

      {/* Dark/Light-safe Full AI Log Viewer (fixes legacy white-on-white #dsLogModal bug!) */}
      <Modal
        open={logModal.open}
        onClose={() => setLogModal({ open: false, title: '', content: '' })}
        title={logModal.title}
        widthClass="max-w-[820px]"
        footer={<Button variant="ghost" onClick={() => setLogModal({ open: false, title: '', content: '' })}>关闭</Button>}
      >
        <pre className="font-num text-xs leading-relaxed whitespace-pre-wrap break-words bg-[var(--bg)] text-[var(--ink)] border border-[var(--border)] rounded-lg p-3.5 max-h-[62vh] overflow-auto">
          {logModal.content}
        </pre>
      </Modal>
    </div>
  );
};
