import React, { useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { toast } from 'sonner';
import { Download, Upload, KeyRound, Copy, AlertTriangle } from 'lucide-react';
import { getJson, postForm, postJson, triggerDownload } from '@/lib/http';
import { Button, Card, ConfirmDialog } from '@/components/ui/Primitives';

export const BackupPage: React.FC = () => {
  const fileRef = useRef<HTMLInputElement | null>(null);
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [restoreConfirm, setRestoreConfirm] = useState(false);
  const [restoring, setRestoring] = useState(false);
  const [resetKeyOpen, setResetKeyOpen] = useState(false);
  const [revealedKey, setRevealedKey] = useState('');

  const { data: settings } = useQuery({
    queryKey: ['settings'],
    queryFn: () => getJson<Record<string, unknown>>('api/web/settings'),
  });

  const doRestore = async () => {
    if (!selectedFile) return;
    setRestoring(true);
    try {
      const fd = new FormData();
      fd.append('file', selectedFile);
      const r = await postForm<{ ok: boolean; msg?: string }>('api/web/backup/import', fd);
      if (r.ok) {
        toast.success(r.msg || '恢复完成，建议重启服务端');
        setSelectedFile(null);
      } else toast.error(r.msg || '恢复失败');
    } catch (ex) {
      toast.error(ex instanceof Error ? ex.message : '恢复失败');
    } finally {
      setRestoring(false);
      setRestoreConfirm(false);
    }
  };

  return (
    <div className="space-y-4">
      <div>
        <h2 className="text-base font-bold tracking-tight">数据库备份恢复与接入密钥</h2>
        <p className="text-xs text-[var(--ink-faint)]">使用并发流排空与唯一 Guid 临时文件执行导出/恢复，全程写入审计日志</p>
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
        <Card title="导出整库 SQL 备份" subtitle="下载当前 MySQL 完整逻辑快照（.sql）">
          <p className="text-xs text-muted leading-relaxed mb-4">
            建议在执行大版本升级、批量修改股票池或恢复旧备份前先导出一次完整备份。
          </p>
          <Button variant="accent" onClick={() => triggerDownload('api/web/backup/export')}>
            <Download className="w-4 h-4" /> 立即导出 .sql 备份
          </Button>
        </Card>

        <Card title="上传 SQL 恢复数据库" subtitle="仅允许 .sql 文件，上限 1 GB">
          <div className="flex items-start gap-2 p-2.5 rounded-lg bg-[var(--up-bg)] border border-[var(--up-border)] text-xs text-[var(--up)] mb-4">
            <AlertTriangle className="w-4 h-4 shrink-0 mt-0.5" />
            <span>恢复操作会覆盖现有数据库数据且不可撤销，恢复后建议重启服务端进程。</span>
          </div>
          <div className="flex items-center gap-2 flex-wrap">
            <input
              ref={fileRef}
              type="file"
              accept=".sql"
              className="hidden"
              onChange={(e) => setSelectedFile(e.target.files?.[0] || null)}
            />
            <Button variant="ghost" onClick={() => fileRef.current?.click()}>
              <Upload className="w-4 h-4" /> 选择 .sql 文件
            </Button>
            {selectedFile && (
              <span className="font-num text-xs text-muted">
                {selectedFile.name} ({(selectedFile.size / 1024 / 1024).toFixed(2)} MB)
              </span>
            )}
            <Button variant="danger" disabled={!selectedFile} onClick={() => setRestoreConfirm(true)}>
              开始恢复
            </Button>
          </div>
        </Card>

        <Card title="客户端接入密钥 (X-Access-Key)" subtitle="防 CC 闸门密钥，所有 /api/v1/client/* 请求必带" className="lg:col-span-2">
          <div className="flex items-center gap-3 flex-wrap text-xs">
            <span className="text-muted">当前状态：</span>
            <code className="font-num px-2.5 py-1 rounded bg-[var(--bg)] border border-[var(--border)] text-[var(--accent)]">
              {revealedKey || (settings?.access_key ? `${String(settings.access_key).slice(0, 4)}••••••••` : '已配置（随机 128-bit）')}
            </code>
            {revealedKey && (
              <Button
                size="xs"
                variant="ghost"
                onClick={() => {
                  void navigator.clipboard.writeText(revealedKey);
                  toast.success('已复制新密钥');
                }}
              >
                <Copy className="w-3 h-3" /> 复制
              </Button>
            )}
            <Button size="xs" variant="warn" onClick={() => setResetKeyOpen(true)}>
              <KeyRound className="w-3.5 h-3.5" /> 轮换重置接入密钥
            </Button>
          </div>
        </Card>
      </div>

      <ConfirmDialog
        open={restoreConfirm}
        onClose={() => setRestoreConfirm(false)}
        onConfirm={doRestore}
        loading={restoring}
        title="确认覆盖恢复数据库"
        description={`确定使用文件 ${selectedFile?.name || ''} 覆盖恢复当前数据库？此操作不可撤销！`}
        confirmLabel="确认覆盖恢复"
      />

      <ConfirmDialog
        open={resetKeyOpen}
        onClose={() => setResetKeyOpen(false)}
        onConfirm={async () => {
          const r = await postJson<{ ok: boolean; access_key?: string; msg?: string }>('api/web/settings/resetkey');
          if (r.ok && r.access_key) {
            setRevealedKey(r.access_key);
            toast.success('接入密钥已轮换，请同步更新所有 QMT 客户端 ACCESS_KEY');
          } else toast.error(r.msg || '重置失败');
          setResetKeyOpen(false);
        }}
        title="轮换客户端 X-Access-Key"
        description="重置后所有在线 QMT 客户端需要更新为新密钥才能继续上报心跳与成交。确认继续？"
        confirmLabel="确认轮换"
      />
    </div>
  );
};
