import React, { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { RefreshCw } from 'lucide-react';
import { getJson } from '@/lib/http';
import { fmtTime, todayIso } from '@/lib/format';
import type { ClientRow } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Badge, Button, Card, EmptyState, Segmented, Switch } from '@/components/ui/Primitives';

const EV_CN: Record<string, string> = {
  connect: '连接',
  disconnect: '断开',
  register: '注册',
  authorize: '授权',
  revoke: '取消授权',
};

export const LogsPage: React.FC = () => {
  const signalrState = useUiStore((s) => s.signalrState);
  const [tab, setTab] = useState<'client' | 'conn'>('client');
  const [clientId, setClientId] = useState('');
  const [level, setLevel] = useState('');
  const [from, setFrom] = useState(() => todayIso());
  const [to, setTo] = useState(() => todayIso());
  const [live, setLive] = useState(true);

  const { data: clients = [] } = useQuery({
    queryKey: ['clients'],
    queryFn: () => getJson<ClientRow[]>('api/web/clients'),
  });

  const buildParams = () => {
    const p = new URLSearchParams();
    if (clientId) p.set('clientId', clientId);
    if (from) p.set('from', String(new Date(`${from}T00:00:00`).getTime()));
    if (to) p.set('to', String(new Date(`${to}T23:59:59`).getTime()));
    if (tab === 'client' && level) p.set('level', level);
    return p.toString();
  };

  const { data: connRows = [], isFetching: connBusy, refetch: refetchConn } = useQuery({
    queryKey: ['connlogs', clientId, from, to],
    queryFn: () => getJson<Array<Record<string, unknown>>>(`api/web/connlogs?${buildParams()}`),
    enabled: tab === 'conn',
    refetchInterval: live ? (signalrState === 'connected' ? 20_000 : 8_000) : false,
  });

  const { data: cliRows = [], isFetching: cliBusy, refetch: refetchCli } = useQuery({
    queryKey: ['clientlogs', clientId, level, from, to],
    queryFn: () => getJson<Array<Record<string, unknown>>>(`api/web/clientlogs?${buildParams()}`),
    enabled: tab === 'client',
    refetchInterval: live ? (signalrState === 'connected' ? 15_000 : 5_000) : false,
  });

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">运行与策略日志</h2>
          <p className="text-xs text-[var(--ink-faint)]">客户端 Python `_log` 转发流与连接/断线/授权审计事件</p>
        </div>
        <Segmented
          value={tab}
          onChange={setTab}
          size="xs"
          options={[
            { value: 'client', label: `策略日志 (${cliRows.length})` },
            { value: 'conn', label: `连接事件 (${connRows.length})` },
          ]}
        />
      </div>

      <Card>
        <div className="flex items-center gap-2 flex-wrap">
          <select className="term-select min-w-[170px]" value={clientId} onChange={(e) => setClientId(e.target.value)}>
            <option value="">全部客户端</option>
            {clients.map((c) => <option key={c.client_id} value={c.client_id}>{c.name || c.account}</option>)}
          </select>
          {tab === 'client' && (
            <select className="term-select" value={level} onChange={(e) => setLevel(e.target.value)}>
              <option value="">全部级别</option>
              <option value="info">info</option>
              <option value="warn">warn</option>
              <option value="error">error</option>
            </select>
          )}
          <input type="date" className="term-input font-num" value={from} onChange={(e) => setFrom(e.target.value)} />
          <span className="text-xs text-faint">至</span>
          <input type="date" className="term-input font-num" value={to} onChange={(e) => setTo(e.target.value)} />
          <Button size="xs" variant="ghost" onClick={() => { const t = todayIso(); setFrom(t); setTo(t); }}>今天</Button>
          <Button size="xs" variant="primary" loading={tab === 'client' ? cliBusy : connBusy} onClick={() => void (tab === 'client' ? refetchCli() : refetchConn())}>
            <RefreshCw className="w-3.5 h-3.5" /> 刷新
          </Button>
          <div className="ml-auto">
            <Switch checked={live} onChange={setLive} label={<span className="text-xs text-muted">实时跟随</span>} />
          </div>
        </div>
      </Card>

      {tab === 'client' ? (
        <Card noPad>
          <div className="overflow-x-auto max-h-[66vh] bg-[var(--bg)]">
            <table className="term-table font-num text-[11.5px]">
              <thead><tr><th>时间</th><th>客户端</th><th>级别</th><th>标签</th><th>日志内容</th></tr></thead>
              <tbody>
                {cliRows.map((o, i) => {
                  const lv = String(o.level || 'info').toLowerCase();
                  return (
                    <tr key={i}>
                      <td className="whitespace-nowrap text-muted">{fmtTime(Number(o.ts || 0))}</td>
                      <td className="whitespace-nowrap">{String(o.client_name || o.client_id || '')}</td>
                      <td>
                        <Badge tone={lv === 'error' ? 'up' : lv === 'warn' ? 'warn' : 'neutral'}>{lv}</Badge>
                      </td>
                      <td className="text-faint whitespace-nowrap">{String(o.tag || '')}</td>
                      <td className="whitespace-pre-wrap break-all text-[var(--ink)]">{String(o.message || '')}</td>
                    </tr>
                  );
                })}
                {cliRows.length === 0 && <tr><td colSpan={5}><EmptyState text="当日暂无策略日志" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>
      ) : (
        <Card noPad>
          <div className="overflow-x-auto max-h-[66vh]">
            <table className="term-table">
              <thead><tr><th>时间</th><th>客户端</th><th>账号</th><th>事件</th><th>详情</th><th>IP</th></tr></thead>
              <tbody>
                {connRows.map((o, i) => {
                  const ev = String(o.event || '');
                  const detail = o.detail ? (typeof o.detail === 'string' ? o.detail : JSON.stringify(o.detail)) : '';
                  return (
                    <tr key={i}>
                      <td className="font-num text-xs text-muted whitespace-nowrap">{fmtTime(Number(o.ts || 0))}</td>
                      <td className="text-xs"><b>{String(o.name || '')}</b> <span className="font-num text-faint">{String(o.client_id || '')}</span></td>
                      <td className="font-num text-xs">{String(o.account || '')}</td>
                      <td><Badge tone={ev === 'connect' || ev === 'authorize' ? 'down' : ev === 'disconnect' || ev === 'revoke' ? 'up' : 'info'}>{EV_CN[ev] || ev}</Badge></td>
                      <td className="font-num text-xs text-muted max-w-[360px] truncate" title={detail}>{detail}</td>
                      <td className="font-num text-xs text-faint">{String(o.ip || '')}</td>
                    </tr>
                  );
                })}
                {connRows.length === 0 && <tr><td colSpan={6}><EmptyState text="当日暂无连接事件" /></td></tr>}
              </tbody>
            </table>
          </div>
        </Card>
      )}
    </div>
  );
};
