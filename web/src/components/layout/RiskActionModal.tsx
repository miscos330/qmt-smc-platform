import React, { useState } from 'react';
import { ShieldAlert, Ban, RotateCcw } from 'lucide-react';
import { useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Modal, Button } from '@/components/ui/Primitives';
import { postJson } from '@/lib/http';
import { useUiStore } from '@/stores/useUiStore';

const META = {
  kill: {
    title: '紧急急停 (Kill-Switch)',
    desc: '立即将目标/全部客户端置为停止运行，并下发全撤所有活动挂单指令。需管理员二次密码确认。',
    ep: 'api/web/risk/kill-switch',
    btn: '确认立即急停',
    variant: 'danger' as const,
    icon: <ShieldAlert className="w-4 h-4 text-[var(--up)]" />,
  },
  cancel: {
    title: '全撤活动挂单',
    desc: '向目标/全部客户端下发撤单指令，撤销所有未成交挂单（不改变策略自动运行开关）。',
    ep: 'api/web/risk/cancel-all',
    btn: '确认全撤挂单',
    variant: 'warn' as const,
    icon: <Ban className="w-4 h-4 text-[var(--warn)]" />,
  },
  resume: {
    title: '解除急停标记',
    desc: '清除服务端与客户端急停锁定（默认保持停止下单，勾选下方选项才会恢复自动交易）。',
    ep: 'api/web/risk/resume',
    btn: '确认解除急停',
    variant: 'success' as const,
    icon: <RotateCcw className="w-4 h-4 text-[var(--down)]" />,
  },
};

export const RiskActionModal: React.FC = () => {
  const { riskModal, closeRiskModal } = useUiStore();
  const qc = useQueryClient();
  const [password, setPassword] = useState('');
  const [reason, setReason] = useState('');
  const [startRunning, setStartRunning] = useState(false);
  const [cancelAll, setCancelAll] = useState(true);
  const [submitting, setSubmitting] = useState(false);
  const [err, setErr] = useState('');

  const m = META[riskModal.kind];

  const handleClose = () => {
    setPassword('');
    setReason('');
    setStartRunning(false);
    setCancelAll(true);
    setErr('');
    closeRiskModal();
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!password) {
      setErr('请输入当前管理员密码进行二次确认');
      return;
    }
    setErr('');
    setSubmitting(true);
    try {
      const res = await postJson<{ ok: boolean; msg?: string; affected?: number; scope?: string }>(m.ep, {
        clientId: riskModal.clientId || null,
        password,
        reason: reason.trim() || `manual_${riskModal.kind}`,
        cancelAll,
        startRunning: riskModal.kind === 'resume' ? startRunning : false,
      });
      if (!res.ok) {
        setErr(res.msg || '操作被拒绝');
        return;
      }
      toast.success(`${m.title} 已下发（范围：${res.scope || 'ALL'}）`);
      void qc.invalidateQueries({ queryKey: ['compliance'] });
      void qc.invalidateQueries({ queryKey: ['clients'] });
      void qc.invalidateQueries({ queryKey: ['summary'] });
      handleClose();
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : '请求失败');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Modal
      open={riskModal.open}
      onClose={handleClose}
      title={
        <>
          {m.icon}
          <span>{m.title}</span>
        </>
      }
      subtitle={m.desc}
      widthClass="max-w-[460px]"
      footer={
        <>
          <Button variant="ghost" onClick={handleClose} disabled={submitting}>
            取消
          </Button>
          <Button variant={m.variant} onClick={handleSubmit} loading={submitting}>
            {m.btn}
          </Button>
        </>
      }
    >
      <form onSubmit={handleSubmit} className="space-y-3.5">
        <div>
          <label className="block text-xs text-[var(--ink-muted)] mb-1">作用范围</label>
          <input
            className="term-input w-full font-num"
            disabled
            value={riskModal.clientId ? `仅客户端: ${riskModal.clientId}` : '全部已注册客户端（全局）'}
          />
        </div>
        <div>
          <label className="block text-xs text-[var(--ink-muted)] mb-1">审计原因备注</label>
          <input
            className="term-input w-full"
            placeholder={`manual_${riskModal.kind}`}
            value={reason}
            onChange={(e) => setReason(e.target.value)}
          />
        </div>
        {riskModal.kind === 'kill' && (
          <label className="flex items-center gap-2 text-xs text-[var(--ink)] cursor-pointer">
            <input type="checkbox" checked={cancelAll} onChange={(e) => setCancelAll(e.target.checked)} />
            <span>同步下发全撤活动挂单指令</span>
          </label>
        )}
        {riskModal.kind === 'resume' && riskModal.clientId && (
          <label className="flex items-center gap-2 text-xs text-[var(--warn)] cursor-pointer">
            <input type="checkbox" checked={startRunning} onChange={(e) => setStartRunning(e.target.checked)} />
            <span>解除后同时恢复自动交易（默认保持停单）</span>
          </label>
        )}
        <div>
          <label className="block text-xs text-[var(--ink-muted)] mb-1">管理员二次确认密码</label>
          <input
            type="password"
            autoFocus
            autoComplete="current-password"
            className="term-input w-full"
            placeholder="请输入登录密码"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
          />
        </div>
        {err && (
          <div className="text-xs px-3 py-2 rounded-md bg-[var(--up-bg)] text-[var(--up)] border border-[var(--up-border)]">
            {err}
          </div>
        )}
      </form>
    </Modal>
  );
};
