import React, { useEffect, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Bell, Plus, Save, Send, Trash2, ShieldCheck, RefreshCw, CheckCircle2, XCircle } from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { fmtTime } from '@/lib/format';
import { Badge, Button, Card, EmptyState, KpiCard } from '@/components/ui/Primitives';

type AlertKind = 'feishu' | 'wecom' | 'dingtalk' | 'telegram' | 'generic';
type AlertLevel = 'P0' | 'P1' | 'P2';

interface MaskedChannel {
  id: string;
  name: string;
  kind: AlertKind;
  enabled: boolean;
  has_url: boolean;
  webhook_url_masked: string;
  chat_id: string;
  min_level: AlertLevel;
  cooldown_sec: number;
}

interface EditableChannel extends MaskedChannel {
  webhook_url: string; // empty = keep existing URL on server
}

interface DeliveryRecord {
  ts: number;
  channelName: string;
  kind: string;
  level: string;
  title: string;
  ok: boolean;
  detail: string;
}

interface AlertsResponse {
  ok: boolean;
  channels: MaskedChannel[];
  history: DeliveryRecord[];
}

const KIND_META: Record<AlertKind, { label: string; placeholder: string }> = {
  feishu: { label: '飞书 (Interactive Card)', placeholder: 'https://open.feishu.cn/open-apis/bot/v2/hook/...' },
  wecom: { label: '企业微信 (Markdown)', placeholder: 'https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=...' },
  dingtalk: { label: '钉钉机器人 (Markdown)', placeholder: 'https://oapi.dingtalk.com/robot/send?access_token=...' },
  telegram: { label: 'Telegram Bot', placeholder: 'https://api.telegram.org/bot<TOKEN>/sendMessage' },
  generic: { label: '通用 JSON Webhook', placeholder: 'https://hooks.example.com/qmt-smc' },
};

const LEVEL_TONE: Record<string, 'up' | 'warn' | 'info'> = {
  P0: 'up',
  P1: 'warn',
  P2: 'info',
};

export const AlertsPage: React.FC = () => {
  const [draft, setDraft] = useState<EditableChannel[]>([]);
  const [dirty, setDirty] = useState(false);
  const [saving, setSaving] = useState(false);
  const [testingId, setTestingId] = useState<string | null>(null);

  const { data, isFetching, refetch } = useQuery({
    queryKey: ['alerts'],
    queryFn: () => getJson<AlertsResponse>('api/web/alerts'),
  });

  useEffect(() => {
    if (!data?.channels || dirty) return;
    setDraft(data.channels.map((c) => ({ ...c, webhook_url: '' })));
  }, [data?.channels, dirty]);

  const history = data?.history ?? [];
  const enabledCount = draft.filter((c) => c.enabled).length;
  const okCount = history.filter((h) => h.ok).length;
  const failCount = history.length - okCount;

  const updateRow = (idx: number, patch: Partial<EditableChannel>) => {
    setDirty(true);
    setDraft((prev) => prev.map((row, i) => (i === idx ? { ...row, ...patch } : row)));
  };

  const addRow = () => {
    setDirty(true);
    setDraft((prev) => [
      ...prev,
      {
        id: `ch_${Date.now().toString(36)}`,
        name: `告警通道 #${prev.length + 1}`,
        kind: 'feishu',
        enabled: true,
        has_url: false,
        webhook_url_masked: '',
        webhook_url: '',
        chat_id: '',
        min_level: 'P1',
        cooldown_sec: 30,
      },
    ]);
  };

  const removeRow = (idx: number) => {
    setDirty(true);
    setDraft((prev) => prev.filter((_, i) => i !== idx));
  };

  const handleSave = async () => {
    setSaving(true);
    try {
      const payload = {
        channels: draft.map((c) => ({
          id: c.id,
          name: c.name,
          kind: c.kind,
          enabled: c.enabled,
          webhook_url: c.webhook_url.trim(),
          chat_id: c.chat_id.trim(),
          min_level: c.min_level,
          cooldown_sec: Math.max(0, Math.min(3600, Number(c.cooldown_sec) || 0)),
        })),
      };
      const r = await postJson<{ ok: boolean; count?: number; msg?: string; channels?: MaskedChannel[] }>(
        'api/web/alerts',
        payload,
      );
      if (r.ok) {
        toast.success(`已保存 ${r.count ?? draft.length} 个告警通道`);
        setDirty(false);
        if (r.channels) setDraft(r.channels.map((c) => ({ ...c, webhook_url: '' })));
        else void refetch();
      } else {
        toast.error(r.msg || '保存失败');
      }
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '保存失败');
    } finally {
      setSaving(false);
    }
  };

  const handleTest = async (channelId?: string) => {
    if (dirty) {
      toast.warning('请先保存当前修改再发送测试');
      return;
    }
    const key = channelId || '__ALL__';
    setTestingId(key);
    try {
      const r = await postJson<{ ok: boolean; sent: number; results?: DeliveryRecord[] }>('api/web/alerts/test', {
        channelId: channelId ?? null,
      });
      if (r.ok) {
        const passed = (r.results ?? []).filter((x) => x.ok).length;
        if (r.sent === 0) toast.info('没有可发送的已启用通道');
        else if (passed === r.sent) toast.success(`测试推送成功（${passed}/${r.sent}）`);
        else toast.warning(`部分通道失败（成功 ${passed}/${r.sent}），请查看投递记录`);
        void refetch();
      }
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '测试发送失败');
    } finally {
      setTestingId(null);
    }
  };

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight flex items-center gap-2">
            <Bell className="w-4 h-4 text-[var(--accent)]" /> 多渠道分级告警机器人
          </h2>
          <p className="text-xs text-[var(--ink-faint)]">
            支持飞书、企业微信、钉钉、Telegram 与通用 JSON Webhook · 自动掩码 Token、冷却去重与 SSRF 链路本地拦截
          </p>
        </div>
        <div className="flex items-center gap-2">
          <Button size="sm" variant="ghost" loading={isFetching} onClick={() => { setDirty(false); void refetch(); }}>
            <RefreshCw className="w-3.5 h-3.5" /> 刷新
          </Button>
          <Button size="sm" variant="secondary" loading={testingId === '__ALL__'} onClick={() => void handleTest()}>
            <Send className="w-3.5 h-3.5" /> 测试全部
          </Button>
          <Button size="sm" variant="primary" onClick={addRow}>
            <Plus className="w-3.5 h-3.5" /> 新增通道
          </Button>
          <Button size="sm" variant="accent" loading={saving} disabled={!dirty && draft.length === 0} onClick={() => void handleSave()}>
            <Save className="w-3.5 h-3.5" /> {dirty ? '保存更改 *' : '保存配置'}
          </Button>
        </div>
      </div>

      <div className="grid grid-cols-2 lg:grid-cols-4 gap-3">
        <KpiCard label="已配置通道" value={draft.length} sub={`其中已启用 ${enabledCount} 个`} icon={<Bell className="w-4 h-4" />} />
        <KpiCard label="安全策略" value="SSRF 防护" sub="拦截 169.254.0.0/16 与 fe80::" valueClassName="text-[var(--accent)] text-lg" icon={<ShieldCheck className="w-4 h-4" />} />
        <KpiCard label="近期投递成功" value={okCount} sub={`最近 ${history.length} 条记录`} valueClassName="text-down" icon={<CheckCircle2 className="w-4 h-4" />} />
        <KpiCard label="近期投递失败" value={failCount} sub={failCount > 0 ? '请核查 Webhook 密钥与网络' : '链路健康'} valueClassName={failCount > 0 ? 'text-up' : 'text-[var(--ink)]'} icon={<XCircle className="w-4 h-4" />} />
      </div>

      <Card
        title="告警通道清单"
        subtitle="分级规则：P0（急停熔断 / 全撤 / 合规超限）· P1（含客户端断线 / 成交回报 / 解除急停）· P2（含上线恢复 / 连通测试）"
      >
        {draft.length === 0 ? (
          <EmptyState text="尚未配置任何 Webhook 通道，点击右上角「新增通道」接入飞书/企微/钉钉/Telegram" />
        ) : (
          <div className="space-y-3">
            {draft.map((ch, idx) => (
              <div
                key={ch.id}
                className="rounded-[10px] border border-[var(--border)] bg-[var(--surface-2)]/60 p-3 space-y-2.5"
              >
                <div className="flex items-center gap-2.5 flex-wrap">
                  <label className="inline-flex items-center gap-1.5 text-xs font-medium cursor-pointer select-none">
                    <input
                      type="checkbox"
                      checked={ch.enabled}
                      onChange={(e) => updateRow(idx, { enabled: e.target.checked })}
                      className="accent-[var(--accent)]"
                    />
                    <span>{ch.enabled ? '启用' : '停用'}</span>
                  </label>
                  <input
                    className="term-input w-44 text-xs font-semibold"
                    placeholder="通道名称"
                    value={ch.name}
                    onChange={(e) => updateRow(idx, { name: e.target.value })}
                  />
                  <select
                    className="term-select text-xs"
                    value={ch.kind}
                    onChange={(e) => updateRow(idx, { kind: e.target.value as AlertKind })}
                  >
                    {(Object.keys(KIND_META) as AlertKind[]).map((k) => (
                      <option key={k} value={k}>{KIND_META[k].label}</option>
                    ))}
                  </select>
                  <select
                    className="term-select text-xs"
                    value={ch.min_level}
                    onChange={(e) => updateRow(idx, { min_level: e.target.value as AlertLevel })}
                  >
                    <option value="P0">最低级别：P0（仅严重）</option>
                    <option value="P1">最低级别：P1（含成交/断线）</option>
                    <option value="P2">最低级别：P2（全部）</option>
                  </select>
                  <div className="inline-flex items-center gap-1 text-xs text-[var(--ink-muted)]">
                    <span>冷却</span>
                    <input
                      type="number"
                      min={0}
                      max={3600}
                      className="term-input font-num w-20 text-xs text-right"
                      value={ch.cooldown_sec}
                      onChange={(e) => updateRow(idx, { cooldown_sec: Number(e.target.value) })}
                    />
                    <span>秒</span>
                  </div>
                  <div className="ml-auto flex items-center gap-1.5">
                    {ch.has_url && (
                      <Button
                        size="xs"
                        variant="ghost"
                        loading={testingId === ch.id}
                        onClick={() => void handleTest(ch.id)}
                      >
                        <Send className="w-3 h-3" /> 发送测试
                      </Button>
                    )}
                    <Button size="xs" variant="danger" onClick={() => removeRow(idx)}>
                      <Trash2 className="w-3 h-3" />
                    </Button>
                  </div>
                </div>

                <div className="grid grid-cols-1 md:grid-cols-12 gap-2">
                  <div className={ch.kind === 'telegram' ? 'md:col-span-8' : 'md:col-span-12'}>
                    <input
                      type="password"
                      autoComplete="off"
                      className="term-input w-full font-num text-xs"
                      placeholder={
                        ch.has_url
                          ? `已保存（${ch.webhook_url_masked}）— 留空则保持原 Webhook 不变`
                          : KIND_META[ch.kind].placeholder
                      }
                      value={ch.webhook_url}
                      onChange={(e) => updateRow(idx, { webhook_url: e.target.value })}
                    />
                  </div>
                  {ch.kind === 'telegram' && (
                    <div className="md:col-span-4">
                      <input
                        className="term-input w-full font-num text-xs"
                        placeholder="Telegram chat_id (如 -100123456)"
                        value={ch.chat_id}
                        onChange={(e) => updateRow(idx, { chat_id: e.target.value })}
                      />
                    </div>
                  )}
                </div>
              </div>
            ))}
          </div>
        )}
      </Card>

      <Card title="近期投递日志（内存环形缓冲 · 最多 100 条）" noPad>
        <div className="overflow-x-auto max-h-[38vh]">
          <table className="term-table">
            <thead>
              <tr>
                <th>时间</th>
                <th>通道</th>
                <th>类型</th>
                <th>级别</th>
                <th>标题</th>
                <th>结果</th>
                <th>响应摘要</th>
              </tr>
            </thead>
            <tbody>
              {history.map((h, i) => (
                <tr key={`${h.ts}-${i}`}>
                  <td className="font-num text-xs text-[var(--ink-muted)] whitespace-nowrap">{fmtTime(h.ts)}</td>
                  <td className="text-xs font-medium">{h.channelName}</td>
                  <td className="text-xs text-[var(--ink-muted)] uppercase font-num">{h.kind}</td>
                  <td>
                    <Badge tone={LEVEL_TONE[h.level] ?? 'neutral'}>{h.level}</Badge>
                  </td>
                  <td className="text-xs">{h.title}</td>
                  <td>
                    <Badge tone={h.ok ? 'down' : 'up'}>{h.ok ? '成功' : '失败'}</Badge>
                  </td>
                  <td className="text-xs font-num text-[var(--ink-muted)] max-w-[300px] truncate" title={h.detail}>
                    {h.detail}
                  </td>
                </tr>
              ))}
              {history.length === 0 && (
                <tr>
                  <td colSpan={7}>
                    <EmptyState text="暂无告警投递记录" />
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
