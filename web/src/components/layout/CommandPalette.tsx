import React, { useMemo, useState } from 'react';
import { Command } from 'cmdk';
import { useNavigate } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { pinyin } from 'pinyin-pro';
import {
  Search,
  CandlestickChart,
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
  ShieldAlert,
  Sun,
  Moon,
  Rows3,
} from 'lucide-react';
import { getJson } from '@/lib/http';
import type { PoolEntry, PositionsDetailResponse } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';

const NAV_ITEMS = [
  { label: '交易总控台 (Command Center)', to: '/admin', keywords: 'home shouye zongkongtai kpi', icon: LayoutDashboard },
  { label: '持仓与下单台 / FVG 计划', to: '/admin/positions', keywords: 'pos chicang xiadan plan fvg', icon: Briefcase },
  { label: '买卖成交对账', to: '/admin/orders', keywords: 'orders maimai chengjiao duizhang', icon: ArrowLeftRight },
  { label: 'SMC/ICT 信号漏斗', to: '/admin/signals', keywords: 'signals xinhao loudou smc ict bos choch', icon: Filter },
  { label: '单股回测实验室', to: '/admin/backtest', keywords: 'backtest huice', icon: FlaskConical },
  { label: '股票池与 AI 选股', to: '/admin/pool', keywords: 'pool gupiaochi deepseek ai xuangu bankuai', icon: Layers },
  { label: '自动做T实验室', to: '/admin/dayt', keywords: 'dayt zuot gaopao dixi', icon: Repeat },
  { label: '多维收益报表 (QuantStats)', to: '/admin/report', keywords: 'report baobiao jingzhi huiche rili', icon: LineChart },
  { label: '资金与风控参数', to: '/admin/risk', keywords: 'risk fengkong zijin canshu atr ma', icon: SlidersHorizontal },
  { label: '客户管理', to: '/admin/customers', keywords: 'customers kehu yonghu yanma', icon: Users },
  { label: '操作员与投顾', to: '/admin/team', keywords: 'operator advisor tougu caozuoyuan', icon: UserCog },
  { label: '公告管理', to: '/admin/announce', keywords: 'announce gonggao', icon: Megaphone },
  { label: '运行与策略日志', to: '/admin/logs', keywords: 'logs rizhi lianjie python', icon: Terminal },
  { label: '多渠道告警机器人 (Webhook)', to: '/admin/alerts', keywords: 'alerts gaojing webhook feishu wecom dingtalk telegram', icon: Bell },
  { label: '备份恢复与接入密钥', to: '/admin/backup', keywords: 'backup beifen huifu sql key', icon: DatabaseBackup },
];

function toPinyinKeys(name: string): string {
  if (!name) return '';
  try {
    const first = pinyin(name, { pattern: 'first', toneType: 'none', type: 'array' }).join('');
    const full = pinyin(name, { toneType: 'none', type: 'array' }).join('');
    return `${name} ${first} ${full}`.toLowerCase();
  } catch {
    return name.toLowerCase();
  }
}

export const CommandPalette: React.FC = () => {
  const { cmdOpen, setCmdOpen, openChart, openRiskModal, toggleTheme, toggleDensity, theme } = useUiStore();
  const navigate = useNavigate();
  const [query, setQuery] = useState('');

  const { data: pool = [] } = useQuery({
    queryKey: ['pool'],
    queryFn: () => getJson<PoolEntry[]>('api/web/pool'),
    enabled: cmdOpen,
    staleTime: 60_000,
  });

  const { data: posData } = useQuery({
    queryKey: ['positions', ''],
    queryFn: () => getJson<PositionsDetailResponse>('api/web/report/positions'),
    enabled: cmdOpen,
    staleTime: 30_000,
  });

  const symbols = useMemo(() => {
    const map = new Map<string, { symbol: string; name: string; tag: string; keys: string }>();
    map.set('000001.SH', {
      symbol: '000001.SH',
      name: '上证指数',
      tag: '大盘基准',
      keys: '000001.sh 000001 上证指数 szzs shangzhengzhishu',
    });
    for (const p of posData?.positions || []) {
      if (!p.symbol || p.symbol.includes('*')) continue;
      const nm = p.name || '';
      map.set(p.symbol, {
        symbol: p.symbol,
        name: nm,
        tag: '当前持仓',
        keys: `${p.symbol.toLowerCase()} ${p.symbol.split('.')[0]} ${toPinyinKeys(nm)}`,
      });
    }
    for (const e of pool || []) {
      if (!e.symbol || map.has(e.symbol)) continue;
      const nm = e.name || '';
      map.set(e.symbol, {
        symbol: e.symbol,
        name: nm,
        tag: e.sector || '股票池',
        keys: `${e.symbol.toLowerCase()} ${e.symbol.split('.')[0]} ${toPinyinKeys(nm)}`,
      });
    }
    return Array.from(map.values());
  }, [pool, posData]);

  const directCode = useMemo(() => {
    const digits = query.replace(/\D/g, '');
    if (digits.length !== 6) return null;
    if (query.toUpperCase().endsWith('.SH') || query.toUpperCase().endsWith('.SZ') || query.toUpperCase().endsWith('.BJ')) {
      return query.trim().toUpperCase();
    }
    const sfx = digits.startsWith('6') ? 'SH' : /^[489]/.test(digits) ? 'BJ' : 'SZ';
    return `${digits}.${sfx}`;
  }, [query]);

  if (!cmdOpen) return null;

  const close = () => {
    setCmdOpen(false);
    setQuery('');
  };

  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center pt-[12vh] px-4 bg-black/60 backdrop-blur-[2px]"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget) close();
      }}
    >
      <div className="w-full max-w-[600px]">
        <Command label="全局搜索与命令面板">
          <div className="flex items-center gap-2.5 px-4 py-3 border-b border-[var(--border)] bg-[var(--bg-elevated)]">
            <Search className="w-4 h-4 text-[var(--ink-faint)] shrink-0" />
            <Command.Input
              autoFocus
              value={query}
              onValueChange={setQuery}
              placeholder="输入股票代码 / 中文 / 拼音首字母（如 gzmt），或搜索页面与操作…"
              className="w-full bg-transparent text-sm text-[var(--ink)] placeholder:text-[var(--ink-faint)] focus:outline-none"
            />
            <kbd className="text-[10px] font-num px-1.5 py-0.5 rounded bg-[var(--surface-2)] text-[var(--ink-faint)] border border-[var(--border)]">
              ESC
            </kbd>
          </div>

          <Command.List className="max-h-[420px] overflow-y-auto p-2 space-y-2">
            <Command.Empty className="py-8 text-center text-xs text-[var(--ink-faint)]">
              未找到匹配项；可直接输入 6 位 A 股代码打开 K 线抽屉。
            </Command.Empty>

            {directCode && (
              <Command.Group heading="直接打开 SMC/ICT K 线" className="text-[11px] font-semibold text-[var(--ink-faint)] px-2">
                <Command.Item
                  value={`direct ${directCode} ${query}`}
                  onSelect={() => {
                    openChart({ symbol: directCode, period: '60m' });
                    close();
                  }}
                  className="flex items-center justify-between gap-2 px-3 py-2 rounded-lg text-[13px] cursor-pointer mt-1"
                >
                  <span className="flex items-center gap-2">
                    <CandlestickChart className="w-4 h-4 text-[var(--accent)]" />
                    <span>打开 K 线抽屉：</span>
                    <span className="font-num font-bold text-[var(--accent)]">{directCode}</span>
                  </span>
                  <span className="text-[11px] text-[var(--ink-faint)]">60m / D1</span>
                </Command.Item>
              </Command.Group>
            )}

            <Command.Group heading="标的快查（支持拼音首字母）" className="text-[11px] font-semibold text-[var(--ink-faint)] px-2">
              {symbols.slice(0, 40).map((s) => (
                <Command.Item
                  key={s.symbol}
                  value={s.keys}
                  onSelect={() => {
                    openChart({ symbol: s.symbol, name: s.name, period: '60m' });
                    close();
                  }}
                  className="flex items-center justify-between gap-2 px-3 py-1.5 rounded-lg text-[13px] cursor-pointer"
                >
                  <span className="flex items-center gap-2 min-w-0">
                    <CandlestickChart className="w-3.5 h-3.5 text-[var(--ink-faint)] shrink-0" />
                    <span className="font-num font-semibold text-[var(--ink)]">{s.symbol}</span>
                    <span className="text-[var(--ink-muted)] truncate">{s.name}</span>
                  </span>
                  <span className="text-[10.5px] px-1.5 py-0.5 rounded bg-[var(--surface-2)] text-[var(--ink-faint)] shrink-0">
                    {s.tag}
                  </span>
                </Command.Item>
              ))}
            </Command.Group>

            <Command.Group heading="页面导航" className="text-[11px] font-semibold text-[var(--ink-faint)] px-2">
              {NAV_ITEMS.map((item) => {
                const Icon = item.icon;
                return (
                  <Command.Item
                    key={item.to}
                    value={`${item.label} ${item.keywords}`}
                    onSelect={() => {
                      navigate(item.to);
                      close();
                    }}
                    className="flex items-center gap-2.5 px-3 py-1.5 rounded-lg text-[13px] cursor-pointer"
                  >
                    <Icon className="w-3.5 h-3.5 text-[var(--ink-muted)]" />
                    <span>{item.label}</span>
                  </Command.Item>
                );
              })}
            </Command.Group>

            <Command.Group heading="快捷动作" className="text-[11px] font-semibold text-[var(--ink-faint)] px-2">
              <Command.Item
                value="kill switch jiting 紧急急停 全撤"
                onSelect={() => {
                  close();
                  openRiskModal('kill');
                }}
                className="flex items-center justify-between px-3 py-1.5 rounded-lg text-[13px] text-[var(--up)] cursor-pointer"
              >
                <span className="flex items-center gap-2">
                  <ShieldAlert className="w-3.5 h-3.5" />
                  <span>触发紧急急停 (Kill-Switch)</span>
                </span>
                <kbd className="text-[10px] font-num opacity-75">Shift+E</kbd>
              </Command.Item>
              <Command.Item
                value="theme zhuti dark light 切换深浅色主题"
                onSelect={() => {
                  toggleTheme();
                  close();
                }}
                className="flex items-center gap-2 px-3 py-1.5 rounded-lg text-[13px] cursor-pointer"
              >
                {theme === 'dark' ? <Sun className="w-3.5 h-3.5" /> : <Moon className="w-3.5 h-3.5" />}
                <span>切换为{theme === 'dark' ? '浅色高对比' : '暗色终端'}主题</span>
              </Command.Item>
              <Command.Item
                value="density midu compact comfortable 切换表格密度"
                onSelect={() => {
                  toggleDensity();
                  close();
                }}
                className="flex items-center gap-2 px-3 py-1.5 rounded-lg text-[13px] cursor-pointer"
              >
                <Rows3 className="w-3.5 h-3.5" />
                <span>切换表格密度（紧凑 / 舒适）</span>
              </Command.Item>
            </Command.Group>
          </Command.List>
        </Command>
      </div>
    </div>
  );
};
