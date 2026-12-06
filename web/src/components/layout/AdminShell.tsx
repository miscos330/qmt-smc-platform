import React, { useEffect } from 'react';
import { NavLink, Outlet, useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  LayoutDashboard,
  Briefcase,
  ArrowLeftRight,
  Filter,
  FlaskConical,
  Layers,
  Repeat,
  LineChart,
  SlidersHorizontal,
  Users,
  UserCog,
  Megaphone,
  Terminal,
  Bell,
  DatabaseBackup,
  Search,
  ShieldAlert,
  Sun,
  Moon,
  Rows3,
  PanelLeftClose,
  PanelLeftOpen,
  LogOut,
  Menu,
  X,
  RefreshCw,
  Wifi,
  WifiOff,
  CandlestickChart,
} from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { cn } from '@/lib/format';
import type { AuthMe, ComplianceFleet, MarketOverview } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { CommandPalette } from './CommandPalette';
import { RiskActionModal } from './RiskActionModal';
import { SymbolChartDrawer } from '@/components/chart/SymbolChartDrawer';

const NAV_GROUPS: Array<{
  title: string;
  items: Array<{ to: string; label: string; icon: React.ComponentType<{ className?: string }>; end?: boolean }>;
}> = [
  {
    title: '监控总览',
    items: [{ to: '/admin', label: '交易总控台', icon: LayoutDashboard, end: true }],
  },
  {
    title: '实盘交易',
    items: [
      { to: '/admin/positions', label: '持仓与计划', icon: Briefcase },
      { to: '/admin/orders', label: '买卖对账', icon: ArrowLeftRight },
    ],
  },
  {
    title: '策略与投研',
    items: [
      { to: '/admin/signals', label: '信号漏斗', icon: Filter },
      { to: '/admin/backtest', label: '单股回测', icon: FlaskConical },
      { to: '/admin/pool', label: '股票池与 AI', icon: Layers },
      { to: '/admin/dayt', label: '自动做T', icon: Repeat },
    ],
  },
  {
    title: '绩效与风控',
    items: [
      { to: '/admin/report', label: '收益报表', icon: LineChart },
      { to: '/admin/risk', label: '资金与风控', icon: SlidersHorizontal },
    ],
  },
  {
    title: '运维与权限',
    items: [
      { to: '/admin/customers', label: '客户管理', icon: Users },
      { to: '/admin/team', label: '操作员与投顾', icon: UserCog },
      { to: '/admin/announce', label: '公告管理', icon: Megaphone },
      { to: '/admin/logs', label: '运行与策略日志', icon: Terminal },
      { to: '/admin/alerts', label: '告警机器人', icon: Bell },
      { to: '/admin/backup', label: '备份恢复', icon: DatabaseBackup },
    ],
  },
];

export const AdminShell: React.FC<{ user: AuthMe }> = ({ user }) => {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const {
    theme,
    density,
    sidebarCollapsed,
    mobileNavOpen,
    unitCompact,
    signalrState,
    toggleTheme,
    toggleDensity,
    toggleSidebar,
    setMobileNavOpen,
    toggleUnitCompact,
    setCmdOpen,
    openRiskModal,
    openChart,
  } = useUiStore();

  const { data: mkt } = useQuery({
    queryKey: ['market-overview'],
    queryFn: () => getJson<MarketOverview>('api/web/market/overview'),
    refetchInterval: signalrState === 'connected' ? 60_000 : 15_000,
  });

  const { data: compResp } = useQuery({
    queryKey: ['compliance'],
    queryFn: () => getJson<{ ok: boolean; data: ComplianceFleet }>('api/web/risk/compliance'),
    refetchInterval: signalrState === 'connected' ? 30_000 : 10_000,
  });
  const comp = compResp?.data;

  // Global keyboard shortcuts: Ctrl+K (palette), Shift+E (kill switch), R (refresh)
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        setCmdOpen(true);
        return;
      }
      const tag = (e.target as HTMLElement | null)?.tagName;
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
      if (e.shiftKey && e.key.toUpperCase() === 'E') {
        e.preventDefault();
        openRiskModal('kill');
      } else if (!e.ctrlKey && !e.metaKey && !e.altKey && e.key.toLowerCase() === 'r') {
        void qc.invalidateQueries();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [setCmdOpen, openRiskModal, qc]);

  const handleLogout = async () => {
    await postJson('api/auth/logout').catch(() => undefined);
    qc.clear();
    navigate('/login', { replace: true });
  };

  const renderNav = (collapsed: boolean, onSelect?: () => void) => (
    <nav className="flex-1 overflow-y-auto py-3 px-2 space-y-4">
      {NAV_GROUPS.map((g) => (
        <div key={g.title}>
          {!collapsed && (
            <div className="px-2.5 mb-1 text-[10.5px] font-semibold tracking-wider text-[var(--ink-faint)] uppercase">
              {g.title}
            </div>
          )}
          <div className="space-y-0.5">
            {g.items.map((item) => {
              const Icon = item.icon;
              return (
                <NavLink
                  key={item.to}
                  to={item.to}
                  end={item.end}
                  onClick={onSelect}
                  title={collapsed ? item.label : undefined}
                  className={({ isActive }) =>
                    cn(
                      'flex items-center gap-2.5 rounded-[8px] px-2.5 py-2 text-[13px] font-medium transition-colors border',
                      collapsed && 'justify-center px-0',
                      isActive
                        ? 'bg-[var(--accent-bg)] text-[var(--accent)] border-[var(--accent)]/35 font-semibold'
                        : 'text-[var(--ink-muted)] border-transparent hover:bg-[var(--surface-2)] hover:text-[var(--ink)]',
                    )
                  }
                >
                  <Icon className="w-4 h-4 shrink-0" />
                  {!collapsed && <span className="truncate">{item.label}</span>}
                </NavLink>
              );
            })}
          </div>
        </div>
      ))}
    </nav>
  );

  const trendBull = mkt?.trend?.action === 'mkt_bull';
  const trendBear = mkt?.trend?.action === 'mkt_bear';
  const gateBuy = mkt?.buy_gate?.action === 'mkt_buyable';

  const compCritical = comp?.global_kill_switched || comp?.status === 'critical';
  const compWarn = comp?.status === 'warn';

  return (
    <div className="h-screen w-screen flex overflow-hidden bg-[var(--bg)] text-[var(--ink)]">
      {/* Desktop Sidebar */}
      <aside
        className={cn(
          'hidden lg:flex flex-col shrink-0 bg-[var(--bg-elevated)] border-r border-[var(--border)] transition-[width] duration-200',
          sidebarCollapsed ? 'w-[60px]' : 'w-[216px]',
        )}
      >
        <div className={cn('h-[52px] flex items-center border-b border-[var(--border)] px-3', sidebarCollapsed ? 'justify-center' : 'justify-between')}>
          <div className="flex items-center gap-2 min-w-0">
            <div className="w-7 h-7 rounded-[7px] bg-[var(--surface-2)] border border-[var(--accent)]/45 flex items-center justify-center shrink-0">
              <CandlestickChart className="w-4 h-4 text-[var(--accent)]" />
            </div>
            {!sidebarCollapsed && (
              <div className="leading-tight truncate">
                <div className="text-[13.5px] font-extrabold tracking-tight">
                  QMT<span className="text-[var(--accent)]">-SMC</span>
                </div>
                <div className="text-[10px] text-[var(--ink-faint)] font-num">TERMINAL v2.0</div>
              </div>
            )}
          </div>
          {!sidebarCollapsed && (
            <button
              type="button"
              onClick={toggleSidebar}
              title="折叠侧边栏"
              className="p-1 rounded text-[var(--ink-faint)] hover:text-[var(--ink)] hover:bg-[var(--surface-2)] cursor-pointer"
            >
              <PanelLeftClose className="w-4 h-4" />
            </button>
          )}
        </div>

        {renderNav(sidebarCollapsed)}

        <div className="p-2 border-t border-[var(--border)]">
          {sidebarCollapsed ? (
            <button
              type="button"
              onClick={toggleSidebar}
              title="展开侧边栏"
              className="w-full py-2 flex justify-center rounded-lg text-[var(--ink-muted)] hover:bg-[var(--surface-2)] cursor-pointer"
            >
              <PanelLeftOpen className="w-4 h-4" />
            </button>
          ) : (
            <div className="flex items-center justify-between px-2 py-1.5 rounded-lg bg-[var(--surface)] border border-[var(--border)] text-xs">
              <div className="min-w-0">
                <div className="font-semibold truncate">{user.username}</div>
                <div className="text-[10.5px] text-[var(--ink-faint)]">管理员</div>
              </div>
              <button
                type="button"
                onClick={handleLogout}
                title="退出登录"
                className="p-1.5 rounded-md text-[var(--ink-muted)] hover:text-[var(--up)] hover:bg-[var(--up-bg)] cursor-pointer"
              >
                <LogOut className="w-3.5 h-3.5" />
              </button>
            </div>
          )}
        </div>
      </aside>

      {/* Mobile Navigation Drawer */}
      {mobileNavOpen && (
        <div
          className="fixed inset-0 z-40 lg:hidden bg-black/60 backdrop-blur-[2px]"
          onMouseDown={(e) => {
            if (e.target === e.currentTarget) setMobileNavOpen(false);
          }}
        >
          <aside className="w-[248px] h-full bg-[var(--bg-elevated)] border-r border-[var(--border)] flex flex-col">
            <div className="h-[52px] flex items-center justify-between px-4 border-b border-[var(--border)]">
              <span className="font-extrabold tracking-tight">
                QMT<span className="text-[var(--accent)]">-SMC</span>
              </span>
              <button type="button" onClick={() => setMobileNavOpen(false)} className="p-1 text-[var(--ink-muted)]">
                <X className="w-5 h-5" />
              </button>
            </div>
            {renderNav(false, () => setMobileNavOpen(false))}
            <div className="p-3 border-t border-[var(--border)] flex items-center justify-between text-xs">
              <span>{user.username} (管理员)</span>
              <button type="button" onClick={handleLogout} className="text-[var(--up)] font-semibold">
                退出
              </button>
            </div>
          </aside>
        </div>
      )}

      {/* Main Column */}
      <div className="flex-1 flex flex-col min-w-0 overflow-hidden">
        {/* Global Top Command Bar */}
        <header className="h-[52px] shrink-0 bg-[var(--bg-elevated)] border-b border-[var(--border)] px-3 lg:px-5 flex items-center gap-2.5">
          <button
            type="button"
            onClick={() => setMobileNavOpen(true)}
            className="lg:hidden p-1.5 rounded-md text-[var(--ink-muted)] hover:bg-[var(--surface-2)]"
            aria-label="打开菜单"
          >
            <Menu className="w-5 h-5" />
          </button>

          {/* Ctrl+K Search Trigger */}
          <button
            type="button"
            onClick={() => setCmdOpen(true)}
            className="flex items-center gap-2 h-8 px-3 rounded-[8px] bg-[var(--bg)] border border-[var(--border)] hover:border-[var(--border-strong)] text-xs text-[var(--ink-faint)] min-w-[160px] sm:w-[270px] cursor-pointer transition-colors"
          >
            <Search className="w-3.5 h-3.5 shrink-0" />
            <span className="truncate flex-1 text-left">搜代码 / 拼音 / 页面…</span>
            <kbd className="hidden sm:inline-block font-num text-[10px] px-1.5 py-[1px] rounded bg-[var(--surface-2)] border border-[var(--border)] text-[var(--ink-muted)]">
              Ctrl K
            </kbd>
          </button>

          {/* Market Structure Lamp (Clickable -> opens 000001.SH chart!) */}
          <button
            type="button"
            onClick={() => openChart({ symbol: '000001.SH', name: '上证指数', period: '60m' })}
            title="点击查看上证指数 (000001.SH) SMC/ICT 结构图"
            className="hidden xl:inline-flex items-center gap-2 h-8 px-2.5 rounded-[8px] bg-[var(--surface)] border border-[var(--border)] hover:border-[var(--border-strong)] text-[11.5px] cursor-pointer"
          >
            <span className="text-[var(--ink-faint)]">上证</span>
            <span className={cn('font-semibold', trendBull ? 'text-up' : trendBear ? 'text-down' : 'text-muted')}>
              {trendBull ? '▲ 看涨' : trendBear ? '▼ 看跌' : '— 未知'}
            </span>
            <span className="text-[var(--border-strong)]">|</span>
            <span className={cn('font-semibold', gateBuy ? 'text-up' : 'text-muted')}>
              {mkt?.buy_gate ? (gateBuy ? '闸开·可买' : '闸关·观望') : '闸未知'}
            </span>
          </button>

          {/* Compliance Quota Pill */}
          {comp && (
            <button
              type="button"
              onClick={() => navigate('/admin')}
              title="2025-07-07 程序化交易合规配额（日上限 20,000 / 预警 18,000）"
              className={cn(
                'hidden md:inline-flex items-center gap-1.5 h-8 px-2.5 rounded-[8px] border text-[11.5px] font-num cursor-pointer',
                compCritical
                  ? 'bg-[var(--up-bg)] text-[var(--up)] border-[var(--up-border)] font-bold'
                  : compWarn
                    ? 'bg-[var(--warn-bg)] text-[var(--warn)] border-[var(--warn-border)] font-semibold'
                    : 'bg-[var(--surface)] text-[var(--ink-muted)] border-[var(--border)]',
              )}
            >
              <span
                className={cn(
                  'w-1.5 h-1.5 rounded-full',
                  compCritical ? 'bg-[var(--up)] animate-pulse' : compWarn ? 'bg-[var(--warn)]' : 'bg-[var(--down)]',
                )}
              />
              {comp.global_kill_switched ? (
                <span>KILL-SWITCH 已激活</span>
              ) : (
                <span>
                  报撤 {comp.aggregate.total_events_today.toLocaleString()}/{comp.limits.daily_hard.toLocaleString()}
                </span>
              )}
            </button>
          )}

          <div className="flex-1" />

          {/* SignalR Live Status */}
          <span
            title={
              signalrState === 'connected'
                ? 'SignalR 实时推送已连接'
                : signalrState === 'reconnecting'
                  ? 'SignalR 重连中（已自动降级轮询）'
                  : '实时推送离线（使用低频轮询兜底）'
            }
            className={cn(
              'hidden sm:inline-flex items-center gap-1 h-7 px-2 rounded-full text-[11px] font-medium border',
              signalrState === 'connected'
                ? 'bg-[var(--down-bg)] text-[var(--down)] border-[var(--down-border)]'
                : signalrState === 'reconnecting'
                  ? 'bg-[var(--warn-bg)] text-[var(--warn)] border-[var(--warn-border)]'
                  : 'bg-[var(--surface)] text-[var(--ink-faint)] border-[var(--border)]',
            )}
          >
            {signalrState === 'connected' ? <Wifi className="w-3 h-3" /> : <WifiOff className="w-3 h-3" />}
            <span>{signalrState === 'connected' ? '实时' : signalrState === 'reconnecting' ? '重连' : '轮询'}</span>
          </span>

          {/* Quick Toolbar Buttons */}
          <button
            type="button"
            onClick={toggleUnitCompact}
            title="切换金额显示单位（精确元 / 万·亿缩写）"
            className="hidden sm:inline-flex items-center justify-center h-8 px-2 rounded-[7px] border border-[var(--border)] text-[11px] font-num font-semibold text-[var(--ink-muted)] hover:text-[var(--ink)] hover:bg-[var(--surface-2)] cursor-pointer"
          >
            {unitCompact ? '万/亿' : '元'}
          </button>
          <button
            type="button"
            onClick={toggleDensity}
            title={`切换表格密度（当前：${density === 'compact' ? '紧凑' : '舒适'}）`}
            className={cn(
              'hidden sm:inline-flex items-center justify-center h-8 w-8 rounded-[7px] border cursor-pointer transition-colors',
              density === 'compact'
                ? 'bg-[var(--accent-bg)] text-[var(--accent)] border-[var(--accent)]/40'
                : 'border-[var(--border)] text-[var(--ink-muted)] hover:text-[var(--ink)] hover:bg-[var(--surface-2)]',
            )}
          >
            <Rows3 className="w-3.5 h-3.5" />
          </button>
          <button
            type="button"
            onClick={toggleTheme}
            title="切换深/浅色主题"
            className="inline-flex items-center justify-center h-8 w-8 rounded-[7px] border border-[var(--border)] text-[var(--ink-muted)] hover:text-[var(--ink)] hover:bg-[var(--surface-2)] cursor-pointer"
          >
            {theme === 'dark' ? <Sun className="w-3.5 h-3.5" /> : <Moon className="w-3.5 h-3.5" />}
          </button>
          <button
            type="button"
            onClick={() => void qc.invalidateQueries()}
            title="刷新数据 (快捷键 R)"
            className="inline-flex items-center justify-center h-8 w-8 rounded-[7px] border border-[var(--border)] text-[var(--ink-muted)] hover:text-[var(--ink)] hover:bg-[var(--surface-2)] cursor-pointer"
          >
            <RefreshCw className="w-3.5 h-3.5" />
          </button>

          {/* Kill-Switch CTA */}
          <button
            type="button"
            onClick={() => openRiskModal('kill')}
            title="紧急急停并全撤挂单（Shift+E，需二次密码）"
            className="inline-flex items-center gap-1.5 h-8 px-3 rounded-[8px] bg-[var(--up-bg)] text-[var(--up)] border border-[var(--up-border)] hover:brightness-115 text-xs font-bold cursor-pointer shrink-0"
          >
            <ShieldAlert className="w-3.5 h-3.5" />
            <span className="hidden sm:inline">紧急急停</span>
          </button>
        </header>

        {/* Scrollable Workspace */}
        <main className="flex-1 overflow-y-auto p-3.5 lg:p-5">
          <div className="max-w-[1620px] mx-auto space-y-4">
            <Outlet />
          </div>
        </main>
      </div>

      {/* Global Overlays */}
      <CommandPalette />
      <RiskActionModal />
      <SymbolChartDrawer />
    </div>
  );
};
