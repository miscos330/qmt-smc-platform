import React, { useEffect } from 'react';
import { HashRouter, Navigate, Route, Routes } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Toaster } from 'sonner';
import { Loader2 } from 'lucide-react';
import { getJson } from '@/lib/http';
import { startTerminalRealtime } from '@/lib/realtime';
import type { AuthMe } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { LoginPage } from '@/pages/LoginPage';
import { AdminShell } from '@/components/layout/AdminShell';
import { HomePage } from '@/pages/admin/HomePage';
import { PositionsPage } from '@/pages/admin/PositionsPage';
import { OrdersPage } from '@/pages/admin/OrdersPage';
import { SignalsPage } from '@/pages/admin/SignalsPage';
import { BacktestPage } from '@/pages/admin/BacktestPage';
import { PoolPage } from '@/pages/admin/PoolPage';
import { DayTPage } from '@/pages/admin/DayTPage';
import { ReportPage } from '@/pages/admin/ReportPage';
import { RiskConfigPage } from '@/pages/admin/RiskConfigPage';
import { CustomersPage } from '@/pages/admin/CustomersPage';
import { TeamPage } from '@/pages/admin/TeamPage';
import { AnnouncePage } from '@/pages/admin/AnnouncePage';
import { LogsPage } from '@/pages/admin/LogsPage';
import { BackupPage } from '@/pages/admin/BackupPage';
import { AlertsPage } from '@/pages/admin/AlertsPage';
import { CustomerDashboardPage } from '@/pages/CustomerDashboardPage';
import { AdvisorPortalPage } from '@/pages/AdvisorPortalPage';
import { OperatorDayTPage } from '@/pages/OperatorDayTPage';

function homePathForRole(role?: string): string {
  if (role === 'admin') return '/admin';
  if (role === 'operator') return '/operator';
  if (role === 'advisor') return '/advisor';
  return '/dashboard';
}

const AuthGate: React.FC = () => {
  const qc = useQueryClient();
  const { data: me, isLoading } = useQuery({
    queryKey: ['auth-me'],
    queryFn: async () => {
      try {
        const d = await getJson<AuthMe>('api/auth/me');
        return d && d.ok ? d : null;
      } catch {
        return null;
      }
    },
    retry: false,
    staleTime: 60_000,
  });

  useEffect(() => {
    if (!me?.ok) return;
    return startTerminalRealtime(qc);
  }, [me?.ok, qc]);

  if (isLoading) {
    return (
      <div className="min-h-screen flex items-center justify-center bg-[var(--bg)] text-[var(--ink-muted)] gap-2 text-sm">
        <Loader2 className="w-4 h-4 animate-spin text-[var(--accent)]" />
        <span>正在初始化交易终端…</span>
      </div>
    );
  }

  return (
    <Routes>
      <Route path="/login" element={me ? <Navigate to={homePathForRole(me.role)} replace /> : <LoginPage />} />
      <Route path="/" element={<Navigate to={me ? homePathForRole(me.role) : '/login'} replace />} />

      {/* Admin 5-Group Workspace */}
      <Route
        path="/admin"
        element={!me ? <Navigate to="/login" replace /> : me.role !== 'admin' ? <Navigate to={homePathForRole(me.role)} replace /> : <AdminShell user={me} />}
      >
        <Route index element={<HomePage />} />
        <Route path="positions" element={<PositionsPage />} />
        <Route path="orders" element={<OrdersPage />} />
        <Route path="signals" element={<SignalsPage />} />
        <Route path="backtest" element={<BacktestPage />} />
        <Route path="pool" element={<PoolPage />} />
        <Route path="dayt" element={<DayTPage />} />
        <Route path="report" element={<ReportPage />} />
        <Route path="risk" element={<RiskConfigPage />} />
        <Route path="customers" element={<CustomersPage />} />
        <Route path="team" element={<TeamPage />} />
        <Route path="announce" element={<AnnouncePage />} />
        <Route path="logs" element={<LogsPage />} />
        <Route path="alerts" element={<AlertsPage />} />
        <Route path="backup" element={<BackupPage />} />
      </Route>

      {/* Customer Portal */}
      <Route
        path="/dashboard"
        element={!me ? <Navigate to="/login" replace /> : me.role === 'admin' ? <Navigate to="/admin" replace /> : <CustomerDashboardPage user={me} />}
      />

      {/* Advisor Masked Portal */}
      <Route
        path="/advisor"
        element={!me ? <Navigate to="/login" replace /> : me.role !== 'advisor' ? <Navigate to={homePathForRole(me.role)} replace /> : <AdvisorPortalPage user={me} />}
      />

      {/* Mobile Day-T Operator PWA */}
      <Route
        path="/operator"
        element={!me ? <Navigate to="/login" replace /> : me.role !== 'operator' ? <Navigate to={homePathForRole(me.role)} replace /> : <OperatorDayTPage user={me} />}
      />

      <Route path="*" element={<Navigate to={me ? homePathForRole(me.role) : '/login'} replace />} />
    </Routes>
  );
};

export const App: React.FC = () => {
  const theme = useUiStore((s) => s.theme);
  return (
    <HashRouter>
      <AuthGate />
      <Toaster
        position="top-right"
        theme={theme}
        richColors
        closeButton
        toastOptions={{ duration: 3200 }}
      />
    </HashRouter>
  );
};
