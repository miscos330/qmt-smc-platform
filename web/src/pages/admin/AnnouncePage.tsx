import React, { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Plus, Pencil, Trash2 } from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { fmtTime, truthy } from '@/lib/format';
import type { AnnouncementRow } from '@/lib/types';
import { Badge, Button, Card, ConfirmDialog, EmptyState, Modal, Switch } from '@/components/ui/Primitives';

export const AnnouncePage: React.FC = () => {
  const { data: rows = [], refetch } = useQuery({
    queryKey: ['announcements'],
    queryFn: () => getJson<AnnouncementRow[]>('api/web/announcements'),
  });

  const [dlg, setDlg] = useState<{ open: boolean; id: number; title: string; content: string; popup: boolean; enabled: boolean }>({
    open: false,
    id: 0,
    title: '',
    content: '',
    popup: false,
    enabled: true,
  });
  const [delId, setDelId] = useState<number | null>(null);

  const save = async () => {
    if (!dlg.title.trim()) {
      toast.error('标题必填');
      return;
    }
    await postJson('api/web/announcements', {
      id: dlg.id || null,
      title: dlg.title.trim(),
      content: dlg.content,
      popup: dlg.popup,
      enabled: dlg.enabled,
    });
    toast.success('公告已保存');
    setDlg({ open: false, id: 0, title: '', content: '', popup: false, enabled: true });
    void refetch();
  };

  return (
    <div className="space-y-4">
      <div className="flex items-center justify-between">
        <div>
          <h2 className="text-base font-bold tracking-tight">公告管理</h2>
          <p className="text-xs text-[var(--ink-faint)]">向客户终端推送系统公告或登录弹窗提醒</p>
        </div>
        <Button size="sm" variant="accent" onClick={() => setDlg({ open: true, id: 0, title: '', content: '', popup: false, enabled: true })}>
          <Plus className="w-3.5 h-3.5" /> 新建公告
        </Button>
      </div>

      <Card noPad>
        <div className="overflow-x-auto">
          <table className="term-table">
            <thead><tr><th>ID</th><th>标题</th><th>登录弹窗</th><th>状态</th><th>更新时间</th><th className="text-right">操作</th></tr></thead>
            <tbody>
              {rows.map((a) => (
                <tr key={a.id}>
                  <td className="font-num text-xs text-faint">{a.id}</td>
                  <td className="font-medium">{a.title}</td>
                  <td><Badge tone={truthy(a.popup) ? 'accent' : 'neutral'}>{truthy(a.popup) ? '弹窗' : '普通'}</Badge></td>
                  <td><Badge tone={truthy(a.enabled) ? 'down' : 'neutral'}>{truthy(a.enabled) ? '启用' : '停用'}</Badge></td>
                  <td className="font-num text-xs text-muted">{fmtTime(a.updated_at)}</td>
                  <td className="text-right space-x-1">
                    <Button size="xs" variant="ghost" onClick={() => setDlg({ open: true, id: a.id, title: a.title, content: a.content, popup: truthy(a.popup), enabled: truthy(a.enabled) })}>
                      <Pencil className="w-3 h-3" /> 编辑
                    </Button>
                    <Button size="xs" variant="danger" onClick={() => setDelId(a.id)}>
                      <Trash2 className="w-3 h-3" /> 删除
                    </Button>
                  </td>
                </tr>
              ))}
              {rows.length === 0 && <tr><td colSpan={6}><EmptyState text="暂无公告" /></td></tr>}
            </tbody>
          </table>
        </div>
      </Card>

      <Modal
        open={dlg.open}
        onClose={() => setDlg({ ...dlg, open: false })}
        title={dlg.id ? '编辑公告' : '新建公告'}
        footer={<><Button variant="ghost" onClick={() => setDlg({ ...dlg, open: false })}>取消</Button><Button variant="accent" onClick={() => void save()}>保存</Button></>}
      >
        <div className="space-y-3 text-xs">
          <div><label className="block text-muted mb-1">标题</label><input className="term-input w-full" value={dlg.title} onChange={(e) => setDlg({ ...dlg, title: e.target.value })} /></div>
          <div><label className="block text-muted mb-1">内容</label><textarea rows={5} className="term-textarea w-full" value={dlg.content} onChange={(e) => setDlg({ ...dlg, content: e.target.value })} /></div>
          <div className="flex gap-5">
            <Switch checked={dlg.popup} onChange={(v) => setDlg({ ...dlg, popup: v })} label="客户登录自动弹窗" />
            <Switch checked={dlg.enabled} onChange={(v) => setDlg({ ...dlg, enabled: v })} label="启用（对用户可见）" />
          </div>
        </div>
      </Modal>

      <ConfirmDialog
        open={delId !== null}
        onClose={() => setDelId(null)}
        onConfirm={async () => {
          if (delId === null) return;
          await postJson('api/web/announcements/delete', { id: delId });
          toast.success('公告已删除');
          setDelId(null);
          void refetch();
        }}
        title="删除公告"
        description="确认永久删除该条公告？"
        confirmLabel="删除"
      />
    </div>
  );
};
