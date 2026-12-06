import React, { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Plus, KeyRound, Pencil, Trash2, EyeOff } from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { acctStatusCn, truthy } from '@/lib/format';
import type { CustomerRow } from '@/lib/types';
import { Badge, Button, Card, ConfirmDialog, EmptyState, Modal, Switch } from '@/components/ui/Primitives';

export const CustomersPage: React.FC = () => {
  const { data: rows = [], refetch } = useQuery({
    queryKey: ['customers'],
    queryFn: () => getJson<CustomerRow[]>('api/web/customers'),
  });

  const [newOpen, setNewOpen] = useState(false);
  const [nf, setNf] = useState({ username: '', webPw: '', tradePw: '', realName: '', displayName: '', expire: '', useRatio: '100', cap: '0', perCap: '5' });

  const [editUser, setEditUser] = useState<CustomerRow | null>(null);
  const [ef, setEf] = useState({ realName: '', displayName: '', expire: '', maskHoldings: false });

  const [pwUser, setPwUser] = useState<CustomerRow | null>(null);
  const [pf, setPf] = useState({ webPw: '', tradePw: '' });

  const [delUser, setDelUser] = useState<CustomerRow | null>(null);

  const handleCreate = async () => {
    if (!nf.username.trim() || !nf.webPw || !nf.tradePw) {
      toast.error('登录用户名、Web 密码与交易密码必填');
      return;
    }
    try {
      await postJson('api/web/createcustomer', {
        username: nf.username.trim(),
        account: nf.username.trim(),
        tradingPassword: nf.tradePw,
        webPassword: nf.webPw,
        realName: nf.realName.trim(),
        displayName: nf.displayName.trim() || nf.username.trim(),
        expire: nf.expire,
        capitalLimit: Number(nf.cap) || 0,
        perStockLimit: 0,
        strategyParams: {
          program_use_ratio: Number(nf.useRatio) || 0,
          per_stock_capital_ratio: Number(nf.perCap) || 0,
          per_stock_risk_ratio: 0,
          sizing_basis: 'total',
          enable_tp: true,
          enable_sl: true,
          enable_atr_stop: true,
          m_atr: 2,
        },
      });
      toast.success(`已创建客户 ${nf.username.trim()}`);
      setNewOpen(false);
      setNf({ username: '', webPw: '', tradePw: '', realName: '', displayName: '', expire: '', useRatio: '100', cap: '0', perCap: '5' });
      void refetch();
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '创建失败');
    }
  };

  const handleUpdate = async () => {
    if (!editUser) return;
    try {
      await postJson('api/web/customers/update', {
        userId: editUser.id,
        realName: ef.realName,
        displayName: ef.displayName,
        expire: ef.expire,
        maskHoldings: ef.maskHoldings,
      });
      toast.success('客户信息已更新');
      setEditUser(null);
      void refetch();
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '更新失败');
    }
  };

  const handleResetPw = async () => {
    if (!pwUser) return;
    try {
      await postJson('api/web/customers/resetpw', {
        userId: pwUser.id,
        webPassword: pf.webPw,
        tradingPassword: pf.tradePw,
      });
      toast.success('密码已更新');
      setPwUser(null);
      setPf({ webPw: '', tradePw: '' });
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '改密失败');
    }
  };

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h2 className="text-base font-bold tracking-tight">客户管理</h2>
          <p className="text-xs text-[var(--ink-faint)]">管理交易账户、Web 登录权限、到期时间与客户侧持仓代码/名称掩码</p>
        </div>
        <Button size="sm" variant="accent" onClick={() => setNewOpen(true)}>
          <Plus className="w-3.5 h-3.5" /> 新建客户
        </Button>
      </div>

      <Card noPad>
        <div className="overflow-x-auto">
          <table className="term-table">
            <thead>
              <tr>
                <th>ID</th>
                <th>登录名 (=连接账号)</th>
                <th>姓名</th>
                <th>显示名</th>
                <th>状态</th>
                <th>到期日</th>
                <th>持仓掩码</th>
                <th className="text-right">操作</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((u) => (
                <tr key={u.id}>
                  <td className="font-num text-xs text-faint">{u.id}</td>
                  <td className="font-num font-semibold">{u.username}</td>
                  <td>{u.real_name || '—'}</td>
                  <td>{u.display_name || '—'}</td>
                  <td>
                    <Badge tone={u.status === 'active' ? 'down' : u.status === 'frozen' ? 'warn' : 'neutral'}>
                      {acctStatusCn(u.status)}
                    </Badge>
                  </td>
                  <td className="font-num text-xs text-muted">{u.expire_at ? u.expire_at.slice(0, 10) : '不限'}</td>
                  <td>
                    {truthy(u.mask_holdings) ? (
                      <Badge tone="up"><EyeOff className="w-3 h-3" /> 已掩码</Badge>
                    ) : (
                      <span className="text-xs text-faint">关闭</span>
                    )}
                  </td>
                  <td className="text-right whitespace-nowrap space-x-1">
                    <Button
                      size="xs"
                      variant="ghost"
                      onClick={() => {
                        setEditUser(u);
                        setEf({
                          realName: u.real_name || '',
                          displayName: u.display_name || '',
                          expire: u.expire_at ? u.expire_at.slice(0, 10) : '',
                          maskHoldings: truthy(u.mask_holdings),
                        });
                      }}
                    >
                      <Pencil className="w-3 h-3" /> 编辑
                    </Button>
                    <Button size="xs" variant="ghost" onClick={() => { setPwUser(u); setPf({ webPw: '', tradePw: '' }); }}>
                      <KeyRound className="w-3 h-3" /> 改密
                    </Button>
                    <Button size="xs" variant="danger" onClick={() => setDelUser(u)}>
                      <Trash2 className="w-3 h-3" /> 删除
                    </Button>
                  </td>
                </tr>
              ))}
              {rows.length === 0 && <tr><td colSpan={8}><EmptyState text="暂无客户" sub="点击右上角「新建客户」创建首个账户" /></td></tr>}
            </tbody>
          </table>
        </div>
      </Card>

      <Modal
        open={newOpen}
        onClose={() => setNewOpen(false)}
        title="新建客户"
        subtitle="登录用户名即客户端连接服务端的账号标识（配交易密码使用）"
        footer={<><Button variant="ghost" onClick={() => setNewOpen(false)}>取消</Button><Button variant="accent" onClick={() => void handleCreate()}>创建</Button></>}
      >
        <div className="grid grid-cols-2 gap-3 text-xs">
          <div><label className="block text-muted mb-1">登录用户名 *</label><input className="term-input font-num w-full" value={nf.username} onChange={(e) => setNf({ ...nf, username: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">后台登录密码 *</label><input type="password" className="term-input w-full" value={nf.webPw} onChange={(e) => setNf({ ...nf, webPw: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">客户端交易密码 *</label><input type="password" className="term-input w-full" value={nf.tradePw} onChange={(e) => setNf({ ...nf, tradePw: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">到期日（空=不限）</label><input type="date" className="term-input font-num w-full" value={nf.expire} onChange={(e) => setNf({ ...nf, expire: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">真实姓名</label><input className="term-input w-full" value={nf.realName} onChange={(e) => setNf({ ...nf, realName: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">显示名称（脱敏用）</label><input className="term-input w-full" value={nf.displayName} onChange={(e) => setNf({ ...nf, displayName: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">用资最大占比 (%)</label><input type="number" className="term-input font-num w-full" value={nf.useRatio} onChange={(e) => setNf({ ...nf, useRatio: e.target.value, cap: Number(e.target.value) > 0 ? '0' : nf.cap })} /></div>
          <div><label className="block text-muted mb-1">资金绝对上限 (元)</label><input type="number" className="term-input font-num w-full" value={nf.cap} onChange={(e) => setNf({ ...nf, cap: e.target.value, useRatio: Number(e.target.value) > 0 ? '0' : nf.useRatio })} /></div>
          <div><label className="block text-muted mb-1">默认单股上限 (%)</label><input type="number" className="term-input font-num w-full" value={nf.perCap} onChange={(e) => setNf({ ...nf, perCap: e.target.value })} /></div>
        </div>
      </Modal>

      <Modal
        open={Boolean(editUser)}
        onClose={() => setEditUser(null)}
        title={`编辑客户 · ${editUser?.username || ''}`}
        footer={<><Button variant="ghost" onClick={() => setEditUser(null)}>取消</Button><Button variant="accent" onClick={() => void handleUpdate()}>保存</Button></>}
      >
        <div className="space-y-3 text-xs">
          <div className="grid grid-cols-2 gap-3">
            <div><label className="block text-muted mb-1">真实姓名</label><input className="term-input w-full" value={ef.realName} onChange={(e) => setEf({ ...ef, realName: e.target.value })} /></div>
            <div><label className="block text-muted mb-1">显示名</label><input className="term-input w-full" value={ef.displayName} onChange={(e) => setEf({ ...ef, displayName: e.target.value })} /></div>
          </div>
          <div><label className="block text-muted mb-1">到期日（空=不限）</label><input type="date" className="term-input font-num w-full" value={ef.expire} onChange={(e) => setEf({ ...ef, expire: e.target.value })} /></div>
          <div className="p-3 rounded-lg bg-[var(--bg)] border border-[var(--border)]">
            <Switch checked={ef.maskHoldings} onChange={(v) => setEf({ ...ef, maskHoldings: v })} label="开启客户视角持仓掩码" />
            <p className="text-[11px] text-faint mt-1.5">开启后该客户看到的代码为 6****9、名称仅首字，且禁止通过 K 线接口反查真实标的；管理员不受影响。</p>
          </div>
        </div>
      </Modal>

      <Modal
        open={Boolean(pwUser)}
        onClose={() => setPwUser(null)}
        title={`重置密码 · ${pwUser?.username || ''}`}
        widthClass="max-w-[420px]"
        footer={<><Button variant="ghost" onClick={() => setPwUser(null)}>取消</Button><Button variant="accent" onClick={() => void handleResetPw()}>保存</Button></>}
      >
        <div className="space-y-3 text-xs">
          <div><label className="block text-muted mb-1">新 Web 登录密码（留空不改）</label><input type="password" className="term-input w-full" value={pf.webPw} onChange={(e) => setPf({ ...pf, webPw: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">新客户端交易密码（留空不改）</label><input type="password" className="term-input w-full" value={pf.tradePw} onChange={(e) => setPf({ ...pf, tradePw: e.target.value })} /></div>
        </div>
      </Modal>

      <ConfirmDialog
        open={Boolean(delUser)}
        onClose={() => setDelUser(null)}
        onConfirm={async () => {
          if (!delUser?.client_id) {
            toast.error('该客户无关联客户端记录，无法级联删除');
            setDelUser(null);
            return;
          }
          await postJson('api/web/deletecustomer', { clientId: delUser.client_id });
          toast.success(`已级联删除客户 ${delUser.username}`);
          setDelUser(null);
          void refetch();
        }}
        title={`级联删除客户 ${delUser?.username || ''}`}
        description="将同步清理该客户的持仓、订单、信号、回测、计划任务、连接日志、操作员/投顾绑定及登录账号。此操作不可恢复！"
        confirmLabel="确认级联删除"
      />
    </div>
  );
};
