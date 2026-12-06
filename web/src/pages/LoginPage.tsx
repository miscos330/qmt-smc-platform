import React, { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { CandlestickChart, Lock, User, AlertTriangle, ShieldCheck, Sun, Moon } from 'lucide-react';
import { postJson, setCsrfToken } from '@/lib/http';
import { Button } from '@/components/ui/Primitives';
import type { UserRole } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';

export const LoginPage: React.FC = () => {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const { theme, toggleTheme } = useUiStore();
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [loading, setLoading] = useState(false);
  const [err, setErr] = useState('');

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    const u = username.trim();
    if (!u || !password) {
      setErr('请输入用户名和密码');
      return;
    }
    setErr('');
    setLoading(true);
    try {
      const res = await postJson<{ ok: boolean; role?: UserRole; username?: string; csrf_token?: string; msg?: string }>(
        'api/auth/login',
        { username: u, password },
      );
      if (res.ok && res.role) {
        setCsrfToken(res.csrf_token);
        await qc.invalidateQueries({ queryKey: ['auth-me'] });
        const dest =
          res.role === 'admin'
            ? '/admin'
            : res.role === 'operator'
              ? '/operator'
              : res.role === 'advisor'
                ? '/advisor'
                : '/dashboard';
        navigate(dest, { replace: true });
        return;
      }
      setErr(res.msg || '用户名或密码错误');
    } catch (ex) {
      setErr(ex instanceof Error ? ex.message : '无法连接服务器，请稍后重试');
    } finally {
      setLoading(false);
    }
  };

  return (
    <div className="min-h-screen w-full relative flex items-center justify-center p-4 bg-[var(--bg)] overflow-hidden">
      {/* Subtle geometric grid + hairline glow */}
      <div className="fixed inset-0 login-grid pointer-events-none" aria-hidden="true" />
      <div
        className="fixed inset-0 pointer-events-none"
        style={{
          background:
            'radial-gradient(860px 460px at 50% -8%, oklch(0.45 0.08 242 / 0.28), transparent 70%), radial-gradient(560px 360px at 50% 112%, var(--accent-bg), transparent 72%)',
        }}
        aria-hidden="true"
      />

      <button
        type="button"
        onClick={toggleTheme}
        title="切换深/浅色主题"
        className="fixed top-4 right-4 z-10 p-2 rounded-lg bg-[var(--surface)] border border-[var(--border)] text-[var(--ink-muted)] hover:text-[var(--ink)] cursor-pointer"
      >
        {theme === 'dark' ? <Sun className="w-4 h-4" /> : <Moon className="w-4 h-4" />}
      </button>

      <main className="relative z-10 w-full max-w-[400px] bg-[var(--surface)] border border-[var(--border-strong)] rounded-[16px] shadow-[var(--shadow-lg)] p-8">
        <div className="flex items-center gap-3 mb-6">
          <div className="w-10 h-10 rounded-[10px] bg-[var(--surface-2)] border border-[var(--accent)]/45 flex items-center justify-center shrink-0">
            <CandlestickChart className="w-5 h-5 text-[var(--accent)]" />
          </div>
          <div>
            <h1 className="text-xl font-extrabold tracking-tight text-[var(--ink)] leading-tight">
              QMT<span className="text-[var(--accent)]">-SMC</span>
            </h1>
            <p className="text-xs text-[var(--ink-muted)] mt-0.5">A股智能量化交易与合规风控终端</p>
          </div>
        </div>

        <form onSubmit={handleSubmit} className="space-y-4" noValidate>
          <div>
            <label htmlFor="login-user" className="block text-xs font-medium text-[var(--ink-muted)] mb-1.5">
              用户名
            </label>
            <div className="relative">
              <User className="w-4 h-4 text-[var(--ink-faint)] absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
              <input
                id="login-user"
                name="username"
                autoComplete="username"
                autoFocus
                value={username}
                onChange={(e) => setUsername(e.target.value)}
                placeholder="输入管理员 / 客户 / 投顾 / 操作员账号"
                className="term-input w-full pl-9 py-2.5 text-[13.5px]"
              />
            </div>
          </div>

          <div>
            <label htmlFor="login-pass" className="block text-xs font-medium text-[var(--ink-muted)] mb-1.5">
              密码
            </label>
            <div className="relative">
              <Lock className="w-4 h-4 text-[var(--ink-faint)] absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
              <input
                id="login-pass"
                name="password"
                type="password"
                autoComplete="current-password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                placeholder="请输入登录密码"
                className="term-input w-full pl-9 py-2.5 text-[13.5px]"
              />
            </div>
          </div>

          {err && (
            <div
              role="alert"
              className="flex items-center gap-2 px-3 py-2 rounded-[8px] text-xs bg-[var(--up-bg)] text-[var(--up)] border border-[var(--up-border)]"
            >
              <AlertTriangle className="w-4 h-4 shrink-0" />
              <span>{err}</span>
            </div>
          )}

          <Button type="submit" variant="accent" size="lg" loading={loading} className="w-full mt-2">
            登 录 终 端
          </Button>
        </form>

        <div className="mt-6 pt-4 border-t border-[var(--border)] flex items-center justify-between text-[11px] text-[var(--ink-faint)]">
          <span className="inline-flex items-center gap-1">
            <ShieldCheck className="w-3.5 h-3.5 text-[var(--down)]" />
            <span>Cookie + 内存 CSRF 保护</span>
          </span>
          <span className="font-num">v2.0</span>
        </div>
      </main>
    </div>
  );
};
