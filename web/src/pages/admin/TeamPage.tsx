import React, { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Plus, Save, Trash2, History } from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { cn, fmtNum, pnlClass } from '@/lib/format';
import { Badge, Button, Card, ConfirmDialog, EmptyState, Modal, Segmented, Switch } from '@/components/ui/Primitives';

interface OperatorRow {
  operator_id: number;
  username: string;
  display_name?: string;
  accounts: string[];
  dayt_ratio: number;
  enabled: boolean;
  perf?: { rounds?: number; win_rate?: number; total_pnl?: number; return_rate?: number };
}

interface AdvisorRow {
  advisor_id: number;
  username: string;
  display_name?: string;
  accounts: string[];
}

export const TeamPage: React.FC = () => {
  const [tab, setTab] = useState<'operators' | 'advisors'>('operators');
  const [createOpen, setCreateOpen] = useState(false);
  const [cf, setCf] = useState({ username: '', password: '', displayName: '' });

  // Local edit drafts
  const [opDrafts, setOpDrafts] = useState<Record<number, { accounts: string[]; ratio: number; enabled: boolean }>>({});
  const [advDrafts, setAdvDrafts] = useState<Record<number, string[]>>({});
  const [delAdv, setDelAdv] = useState<AdvisorRow | null>(null);
  const [recDlg, setRecDlg] = useState<{ open: boolean; title: string; rows: Array<Record<string, unknown>> }>({
    open: false,
    title: '',
    rows: [],
  });

  const { data: opData, refetch: refetchOps } = useQuery({
    queryKey: ['operators'],
    queryFn: () => getJson<{ accounts?: string[]; operators?: OperatorRow[] }>('api/web/operators'),
  });

  const { data: advData, refetch: refetchAdvs } = useQuery({
    queryKey: ['advisors'],
    queryFn: () => getJson<{ clients?: Array<{ account: string; name?: string; username?: string }>; advisors?: AdvisorRow[] }>('api/web/advisors'),
  });

  const allOpAccts = opData?.accounts || [];
  const operators = opData?.operators || [];
  const allAdvClients = advData?.clients || [];
  const advisors = advData?.advisors || [];

  const getOpDraft = (o: OperatorRow) =>
    opDrafts[o.operator_id] || { accounts: o.accounts || [], ratio: o.dayt_ratio ?? 20, enabled: Boolean(o.enabled) };

  const getAdvDraft = (a: AdvisorRow) => advDrafts[a.advisor_id] ?? (a.accounts || []);

  const handleCreate = async () => {
    if (!cf.username.trim() || !cf.password) {
      toast.error('用户名和密码必填');
      return;
    }
    const ep = tab === 'operators' ? 'api/web/operator/create' : 'api/web/advisor/create';
    try {
      const r = await postJson<{ ok: boolean; msg?: string }>(ep, {
        username: cf.username.trim(),
        password: cf.password,
        display_name: cf.displayName.trim(),
      });
      if (r.ok) {
        toast.success(`已创建${tab === 'operators' ? '操作员' : '投资顾问'} ${cf.username.trim()}`);
        setCreateOpen(false);
        setCf({ username: '', password: '', displayName: '' });
        if (tab === 'operators') void refetchOps();
        else void refetchAdvs();
      } else toast.error(r.msg || '创建失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '创建失败');
    }
  };

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">操作员与投资顾问</h2>
          <p className="text-xs text-[var(--ink-faint)]">分配日内做T操作员（移动端 PWA `/operator`）与只读脱敏投顾（`/advisor`）</p>
        </div>
        <div className="flex items-center gap-2">
          <Segmented
            value={tab}
            onChange={setTab}
            size="xs"
            options={[
              { value: 'operators', label: `做T操作员 (${operators.length})` },
              { value: 'advisors', label: `投资顾问 (${advisors.length})` },
            ]}
          />
          <Button size="sm" variant="accent" onClick={() => setCreateOpen(true)}>
            <Plus className="w-3.5 h-3.5" /> 新建{tab === 'operators' ? '操作员' : '投顾'}
          </Button>
        </div>
      </div>

      {tab === 'operators' ? (
        <Card noPad>
          <div className="overflow-x-auto">
            <table className="term-table">
              <thead>
                <tr>
                  <th>操作员</th>
                  <th>可操作账户（点击切换）</th>
                  <th className="text-right">做T比例%</th>
                  <th className="text-center">启用</th>
                  <th className="text-right">回合 / 胜率</th>
                  <th className="text-right">累计差价</th>
                  <th className="text-right">操作</th>
                </tr>
              </thead>
              <tbody>
                {operators.map((o) => {
                  const d = getOpDraft(o);
                  const p = o.perf || {};
                  return (
                    <tr key={o.operator_id}>
                      <td>
                        <div className="font-semibold">{o.username}</div>
                        <div className="text-[11px] text-faint">{o.display_name || ''}</div>
                      </td>
                      <td>
                        <div className="flex flex-wrap gap-1 max-w-[320px]">
                          {allOpAccts.map((a) => {
                            const on = d.accounts.includes(a);
                            return (
                              <button
                                key={a}
                                type="button"
                                onClick={() => {
                                  const next = on ? d.accounts.filter((x) => x !== a) : [...d.accounts, a];
                                  setOpDrafts((m) => ({ ...m, [o.operator_id]: { ...d, accounts: next } }));
                                }}
                                className={cn(
                                  'font-num text-[11px] px-2 py-0.5 rounded border cursor-pointer',
                                  on
                                    ? 'bg-[var(--accent-bg)] text-[var(--accent)] border-[var(--accent)]/45 font-semibold'
                                    : 'bg-[var(--bg)] text-[var(--ink-faint)] border-[var(--border)]',
                                )}
                              >
                                {a}
                              </button>
                            );
                          })}
                        </div>
                      </td>
                      <td className="text-right">
                        <input
                          type="number"
                          className="term-input font-num w-16 text-right py-0.5 px-1"
                          value={d.ratio}
                          onChange={(e) => setOpDrafts((m) => ({ ...m, [o.operator_id]: { ...d, ratio: Number(e.target.value) || 20 } }))}
                        />
                      </td>
                      <td className="text-center">
                        <Switch checked={d.enabled} onChange={(v) => setOpDrafts((m) => ({ ...m, [o.operator_id]: { ...d, enabled: v } }))} />
                      </td>
                      <td className="text-right font-num text-xs">
                        {p.rounds ?? 0} · {p.win_rate != null ? `${p.win_rate}%` : '—'}
                      </td>
                      <td className={cn('text-right font-num font-semibold', pnlClass(p.total_pnl))}>
                        {fmtNum(p.total_pnl)}
                      </td>
                      <td className="text-right whitespace-nowrap space-x-1">
                        <Button
                          size="xs"
                          variant="accent"
                          onClick={async () => {
                            await postJson('api/web/operator/accounts', { operator_id: o.operator_id, accounts: d.accounts });
                            await postJson('api/web/operator/settings', { operator_id: o.operator_id, dayt_ratio: d.ratio, enabled: d.enabled });
                            toast.success(`已保存 ${o.username}`);
                            void refetchOps();
                          }}
                        >
                          <Save className="w-3 h-3" /> 保存
                        </Button>
                        <Button
                          size="xs"
                          variant="ghost"
                          onClick={async () => {
                            const r = await getJson<{ records?: Array<Record<string, unknown>> }>(`api/web/operator/performance?operatorId=${o.operator_id}`);
                            setRecDlg({ open: true, title: `做T记录 · ${o.username}`, rows: r.records || [] });
                          }}
                        >
                          <History className="w-3 h-3" /> 记录
                        </Button>
                      </td>
                    </tr>
                  );
                })}
                {operators.length === 0 && <tr><td colSpan={7}><EmptyState text="暂无做T操作员" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>
      ) : (
        <Card noPad>
          <div className="overflow-x-auto">
            <table className="term-table">
              <thead>
                <tr>
                  <th>投资顾问</th>
                  <th>所辖客户（只读脱敏视图，点击切换）</th>
                  <th className="text-right">操作</th>
                </tr>
              </thead>
              <tbody>
                {advisors.map((a) => {
                  const sel = getAdvDraft(a);
                  return (
                    <tr key={a.advisor_id}>
                      <td>
                        <div className="font-semibold">{a.username}</div>
                        <div className="text-[11px] text-faint">{a.display_name || ''}</div>
                      </td>
                      <td>
                        <div className="flex flex-wrap gap-1.5">
                          {allAdvClients.map((c) => {
                            const on = sel.includes(c.account);
                            return (
                              <button
                                key={c.account}
                                type="button"
                                onClick={() => {
                                  const next = on ? sel.filter((x) => x !== c.account) : [...sel, c.account];
                                  setAdvDrafts((m) => ({ ...m, [a.advisor_id]: next }));
                                }}
                                className={cn(
                                  'text-xs px-2 py-0.5 rounded border cursor-pointer',
                                  on
                                    ? 'bg-[var(--accent-bg)] text-[var(--accent)] border-[var(--accent)]/45 font-semibold'
                                    : 'bg-[var(--bg)] text-[var(--ink-faint)] border-[var(--border)]',
                                )}
                              >
                                {c.name || c.username || c.account} ({c.account})
                              </button>
                            );
                          })}
                        </div>
                      </td>
                      <td className="text-right whitespace-nowrap space-x-1">
                        <Button
                          size="xs"
                          variant="accent"
                          onClick={async () => {
                            const r = await postJson<{ ok: boolean }>('api/web/advisor/clients', { advisor_id: a.advisor_id, accounts: sel });
                            if (r.ok) { toast.success(`已保存 ${a.username} 分配`); void refetchAdvs(); }
                          }}
                        >
                          <Save className="w-3 h-3" /> 保存
                        </Button>
                        <Button size="xs" variant="danger" onClick={() => setDelAdv(a)}>
                          <Trash2 className="w-3 h-3" /> 删除
                        </Button>
                      </td>
                    </tr>
                  );
                })}
                {advisors.length === 0 && <tr><td colSpan={3}><EmptyState text="暂无投资顾问" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>
      )}

      <Modal
        open={createOpen}
        onClose={() => setCreateOpen(false)}
        title={`创建${tab === 'operators' ? '做T操作员' : '投资顾问'}`}
        widthClass="max-w-[420px]"
        footer={<><Button variant="ghost" onClick={() => setCreateOpen(false)}>取消</Button><Button variant="accent" onClick={() => void handleCreate()}>创建</Button></>}
      >
        <div className="space-y-3 text-xs">
          <div><label className="block text-muted mb-1">登录用户名 *</label><input className="term-input w-full" value={cf.username} onChange={(e) => setCf({ ...cf, username: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">登录密码 *</label><input type="password" className="term-input w-full" value={cf.password} onChange={(e) => setCf({ ...cf, password: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">显示名（可选）</label><input className="term-input w-full" value={cf.displayName} onChange={(e) => setCf({ ...cf, displayName: e.target.value })} /></div>
        </div>
      </Modal>

      <Modal open={recDlg.open} onClose={() => setRecDlg({ open: false, title: '', rows: [] })} title={recDlg.title} widthClass="max-w-[780px]">
        <div className="overflow-x-auto max-h-[60vh]">
          <table className="term-table">
            <thead><tr><th>日期</th><th>账户</th><th>代码</th><th>名称</th><th className="text-right">卖价</th><th className="text-right">量</th><th className="text-right">买价</th><th className="text-right">差价</th><th>状态</th></tr></thead>
            <tbody>
              {recDlg.rows.map((r, i) => {
                const pnl = r.pnl != null ? Number(r.pnl) : null;
                return (
                  <tr key={i}>
                    <td className="font-num text-xs">{String(r.trade_date || '')}</td>
                    <td className="font-num text-xs">{String(r.account || '')}</td>
                    <td className="font-num">{String(r.symbol || '').split('.')[0]}</td>
                    <td>{String(r.name || '')}</td>
                    <td className="text-right font-num text-down">{fmtNum(Number(r.sell_price))}</td>
                    <td className="text-right font-num">{Number(r.sell_qty || 0)}</td>
                    <td className="text-right font-num text-up">{r.buy_price != null ? fmtNum(Number(r.buy_price)) : '—'}</td>
                    <td className={cn('text-right font-num font-semibold', pnlClass(pnl))}>{pnl != null ? fmtNum(pnl) : '—'}</td>
                    <td><Badge tone={r.status === 'done' ? ((pnl || 0) > 0 ? 'up' : 'down') : 'warn'}>{r.status === 'done' ? ((pnl || 0) > 0 ? '成功' : '亏损') : '待买回'}</Badge></td>
                  </tr>
                );
              })}
              {recDlg.rows.length === 0 && <tr><td colSpan={9}><EmptyState text="暂无做T记录" /></td></tr>}
            </tbody>
          </table>
        </div>
      </Modal>

      <ConfirmDialog
        open={Boolean(delAdv)}
        onClose={() => setDelAdv(null)}
        onConfirm={async () => {
          if (!delAdv) return;
          await postJson('api/web/advisor/delete', { advisor_id: delAdv.advisor_id });
          toast.success(`已删除投顾 ${delAdv.username}`);
          setDelAdv(null);
          void refetchAdvs();
        }}
        title={`删除投资顾问 ${delAdv?.username || ''}`}
        description="删除后其账号将无法登录，不影响任何客户交易数据。"
        confirmLabel="确认删除"
      />
    </div>
  );
};
