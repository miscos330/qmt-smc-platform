import React, { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import { CandlestickChart, ChevronRight, CheckCircle2, LogOut, RefreshCw, Volume2, VolumeX, Wifi, WifiOff } from 'lucide-react';
import { getJson, postJson } from '@/lib/http';
import { cn, fmtNum, fmtSigned, pnlClass, todayIso } from '@/lib/format';
import type { AuthMe } from '@/lib/types';
import { useUiStore } from '@/stores/useUiStore';
import { Badge, Button, EmptyState } from '@/components/ui/Primitives';
import { SymbolChartDrawer } from '@/components/chart/SymbolChartDrawer';

interface OpPosition {
  symbol: string;
  name?: string;
  price?: number;
  volume: number;
  can_use_volume: number;
  ratio: number;
  sell_qty: number;
  round_id?: number | null;
  round_status: '' | 'pending' | 'done';
  sell_price?: number | null;
}

interface OpRecord {
  symbol: string;
  name?: string;
  sell_price: number;
  sell_qty: number;
  buy_price?: number;
  pnl?: number;
  status: string;
}

/** Accessible touch/mouse Slide-to-Confirm trading control (prevents accidental taps without blocking confirm()) */
const SlideConfirmButton: React.FC<{
  label: string;
  tone: 'buy' | 'sell';
  disabled?: boolean;
  onConfirm: () => Promise<void>;
}> = ({ label, tone, disabled, onConfirm }) => {
  const trackRef = useRef<HTMLDivElement | null>(null);
  const [pct, setPct] = useState(0);
  const [busy, setBusy] = useState(false);
  const dragging = useRef(false);
  const startX = useRef(0);

  const trigger = async () => {
    if (disabled || busy) return;
    setBusy(true);
    setPct(100);
    try {
      if (typeof navigator !== 'undefined' && 'vibrate' in navigator) navigator.vibrate?.(35);
      await onConfirm();
    } finally {
      setBusy(false);
      setPct(0);
    }
  };

  const onDown = (e: React.PointerEvent) => {
    if (disabled || busy) return;
    dragging.current = true;
    startX.current = e.clientX;
    (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
  };

  const onMove = (e: React.PointerEvent) => {
    if (!dragging.current || !trackRef.current) return;
    const maxW = Math.max(40, trackRef.current.clientWidth - 52);
    const dx = Math.max(0, Math.min(maxW, e.clientX - startX.current));
    setPct((dx / maxW) * 100);
  };

  const onUp = () => {
    if (!dragging.current) return;
    dragging.current = false;
    if (pct >= 78) void trigger();
    else setPct(0);
  };

  const bgTrack = disabled
    ? 'bg-[var(--surface-2)] border-[var(--border)] text-[var(--ink-faint)]'
    : tone === 'buy'
      ? 'bg-[var(--up-bg)] border-[var(--up-border)] text-[var(--up)]'
      : 'bg-[var(--down-bg)] border-[var(--down-border)] text-[var(--down)]';
  const thumbBg = disabled
    ? 'bg-[var(--border-strong)]'
    : tone === 'buy'
      ? 'bg-[var(--up)] text-white'
      : 'bg-[var(--down)] text-white';

  return (
    <div
      ref={trackRef}
      role="button"
      tabIndex={disabled ? -1 : 0}
      aria-disabled={disabled}
      onKeyDown={(e) => {
        if (!disabled && (e.key === 'Enter' || e.key === ' ')) {
          e.preventDefault();
          void trigger();
        }
      }}
      className={cn(
        'relative h-12 w-full rounded-[12px] border overflow-hidden select-none touch-none flex items-center justify-center font-bold text-sm',
        bgTrack,
        disabled && 'opacity-55 cursor-not-allowed',
      )}
    >
      <div
        className="absolute inset-y-0 left-0 opacity-25 transition-[width] duration-75"
        style={{
          width: `${pct}%`,
          backgroundColor: tone === 'buy' ? 'var(--up-hex)' : 'var(--down-hex)',
        }}
      />
      <span className="relative z-0 pointer-events-none pl-8">
        {busy ? '正在下发…' : disabled ? label : `右滑确认 · ${label}`}
      </span>
      <div
        onPointerDown={onDown}
        onPointerMove={onMove}
        onPointerUp={onUp}
        onPointerCancel={onUp}
        style={{ left: `calc(${pct}% * 0.82 + 4px)` }}
        className={cn(
          'absolute top-1 bottom-1 w-11 rounded-[9px] flex items-center justify-center shadow-md cursor-grab active:cursor-grabbing transition-[left]',
          dragging.current ? 'duration-0' : 'duration-200',
          thumbBg,
        )}
      >
        <ChevronRight className="w-5 h-5" />
      </div>
    </div>
  );
};

export const OperatorDayTPage: React.FC<{ user: AuthMe }> = ({ user }) => {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const { signalrState, openChart } = useUiStore();
  const [account, setAccount] = useState('');
  const [sound, setSound] = useState(true);
  const poll = signalrState === 'connected' ? 20_000 : 4_000;

  const { data: me } = useQuery({
    queryKey: ['operator-me'],
    queryFn: () =>
      getJson<{
        ok: boolean;
        username?: string;
        accounts?: string[];
        perf?: { rounds?: number; wins?: number; win_rate?: number; total_pnl?: number };
      }>('api/web/operator/me'),
  });

  useEffect(() => {
    if (!account && me?.accounts?.length) setAccount(me.accounts[0]);
  }, [account, me]);

  const { data: posResp, isFetching, refetch: refetchPos } = useQuery({
    queryKey: ['operator-positions', account],
    queryFn: () =>
      getJson<{ ok: boolean; msg?: string; client_online?: boolean; positions?: OpPosition[] }>(
        `api/web/operator/positions?account=${encodeURIComponent(account)}`,
      ),
    enabled: Boolean(account),
    refetchInterval: poll,
  });

  const { data: recResp, refetch: refetchRec } = useQuery({
    queryKey: ['operator-records'],
    queryFn: () => getJson<{ records?: OpRecord[] }>(`api/web/operator/records?date=${todayIso()}`),
    refetchInterval: poll,
  });

  const { data: perfResp, refetch: refetchPerf } = useQuery({
    queryKey: ['operator-perf'],
    queryFn: () =>
      getJson<{ ok: boolean; perf?: { rounds?: number; wins?: number; win_rate?: number; total_pnl?: number } }>(
        `api/web/operator/perf?from=${todayIso()}`,
      ),
    refetchInterval: poll,
  });

  const beep = () => {
    if (!sound) return;
    try {
      const ctx = new AudioContext();
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.type = 'sine';
      osc.frequency.value = 880;
      gain.gain.value = 0.06;
      osc.connect(gain);
      gain.connect(ctx.destination);
      osc.start();
      osc.stop(ctx.currentTime + 0.12);
    } catch {
      // audio blocked
    }
  };

  const perf = perfResp?.perf || me?.perf || {};
  const online = Boolean(posResp?.client_online);
  const positions = posResp?.positions || [];
  const records = recResp?.records || [];

  const logout = async () => {
    await postJson('api/auth/logout').catch(() => undefined);
    qc.clear();
    navigate('/login', { replace: true });
  };

  return (
    <div className="min-h-screen bg-[var(--bg)] text-[var(--ink)] pb-10">
      <header className="sticky top-0 z-20 h-[52px] px-3.5 bg-[var(--bg-elevated)] border-b border-[var(--border)] flex items-center gap-2">
        <span className="font-extrabold text-base tracking-tight">
          做<span className="text-[var(--accent)]">T</span>终端
        </span>
        <Badge tone={signalrState === 'connected' ? 'down' : 'neutral'}>
          {signalrState === 'connected' ? <Wifi className="w-3 h-3" /> : <WifiOff className="w-3 h-3" />}
          {signalrState === 'connected' ? '实时' : '4s'}
        </Badge>
        <div className="flex-1" />
        <span className="text-xs text-muted">{user.username}</span>
        <button
          type="button"
          onClick={() => setSound((v) => !v)}
          className="p-1.5 rounded-lg border border-[var(--border)] text-[var(--ink-muted)]"
          title="提示音开关"
        >
          {sound ? <Volume2 className="w-4 h-4" /> : <VolumeX className="w-4 h-4" />}
        </button>
        <button
          type="button"
          onClick={() => void logout()}
          className="p-1.5 rounded-lg border border-[var(--border)] text-[var(--ink-muted)]"
          aria-label="退出"
        >
          <LogOut className="w-4 h-4" />
        </button>
      </header>

      <main className="max-w-[560px] mx-auto px-3 pt-3 space-y-3">
        {/* 3 Compact KPI Tiles */}
        <div className="grid grid-cols-3 gap-2">
          <div className="bg-[var(--surface)] border border-[var(--border)] rounded-[12px] p-2.5 text-center">
            <div className="text-[11px] text-muted">今日回合/胜</div>
            <div className="font-num text-base font-extrabold mt-0.5">{perf.rounds ?? 0} / {perf.wins ?? 0}</div>
          </div>
          <div className="bg-[var(--surface)] border border-[var(--border)] rounded-[12px] p-2.5 text-center">
            <div className="text-[11px] text-muted">胜率</div>
            <div className="font-num text-base font-extrabold mt-0.5">{perf.win_rate != null ? `${perf.win_rate}%` : '—'}</div>
          </div>
          <div className="bg-[var(--surface)] border border-[var(--border)] rounded-[12px] p-2.5 text-center">
            <div className="text-[11px] text-muted">累计差价</div>
            <div className={cn('font-num text-base font-extrabold mt-0.5', pnlClass(perf.total_pnl))}>
              {fmtSigned(perf.total_pnl)}
            </div>
          </div>
        </div>

        {/* Account Selector */}
        <div className="flex items-center gap-2">
          <select className="term-select flex-1 h-10 text-sm font-num" value={account} onChange={(e) => setAccount(e.target.value)}>
            {(me?.accounts || []).length === 0 ? (
              <option value="">（管理员未分配账户）</option>
            ) : (
              me!.accounts!.map((a) => <option key={a} value={a}>{a}</option>)
            )}
          </select>
          <Button size="md" variant="ghost" loading={isFetching} onClick={() => { void refetchPos(); void refetchRec(); void refetchPerf(); }}>
            <RefreshCw className="w-4 h-4" />
          </Button>
        </div>

        {account && posResp && !online && (
          <div className="px-3 py-2 rounded-lg bg-[var(--warn-bg)] border border-[var(--warn-border)] text-xs text-[var(--warn)] text-center font-medium">
            ⚠ 该账户 QMT 客户端离线，暂无法下单
          </div>
        )}

        {/* Position Action Cards */}
        {positions.length === 0 ? (
          <div className="bg-[var(--surface)] border border-[var(--border)] rounded-[14px]">
            <EmptyState text={posResp?.ok === false ? posResp.msg || '读取失败' : '该账户当前无持仓'} />
          </div>
        ) : (
          positions.map((p) => {
            const pending = p.round_status === 'pending';
            const done = p.round_status === 'done';
            const estSpread = pending && p.sell_price != null && p.price != null ? (p.sell_price - p.price) * p.sell_qty : null;
            return (
              <div
                key={p.symbol}
                className={cn(
                  'bg-[var(--surface)] border rounded-[14px] p-3.5 space-y-2.5',
                  pending ? 'border-[var(--accent)]/60 ring-1 ring-[var(--accent)]/25' : 'border-[var(--border)]',
                )}
              >
                <div className="flex items-baseline justify-between gap-2">
                  <button
                    type="button"
                    onClick={() => openChart({ symbol: p.symbol, name: p.name, period: 'timeline' })}
                    className="flex items-baseline gap-2 text-left cursor-pointer"
                  >
                    <span className="font-num font-extrabold text-[17px]">{p.symbol.split('.')[0]}</span>
                    <span className="text-xs text-muted">{p.name || ''}</span>
                    <CandlestickChart className="w-3.5 h-3.5 text-[var(--accent)] self-center" />
                  </button>
                  <span className="font-num text-xl font-extrabold">{fmtNum(p.price)}</span>
                </div>

                <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted font-num">
                  <span>持仓 {p.volume}</span>
                  <span>可用 {p.can_use_volume}</span>
                  <span>T比例 {p.ratio}%</span>
                  {pending && p.sell_price != null && (
                    <span className={cn('font-semibold', pnlClass(estSpread))}>
                      已卖 @{fmtNum(p.sell_price)} · 预估 {estSpread != null ? fmtSigned(estSpread) : '—'}
                    </span>
                  )}
                </div>

                {pending ? (
                  <SlideConfirmButton
                    tone="buy"
                    disabled={!online}
                    label={`T买 买回 ${p.sell_qty} 股`}
                    onConfirm={async () => {
                      const d = await postJson<{ ok: boolean; pnl?: number; success?: boolean; msg?: string }>('api/web/operator/buy', { round_id: p.round_id });
                      if (d.ok) {
                        beep();
                        toast.success(`已下发 T买 · 差价 ${fmtSigned(d.pnl)}${d.success ? ' ✓盈利' : ''}`);
                      } else toast.error(d.msg || 'T买失败');
                      void refetchPos();
                      void refetchRec();
                      void refetchPerf();
                    }}
                  />
                ) : done ? (
                  <div className="h-10 rounded-[10px] bg-[var(--surface-2)] flex items-center justify-center gap-1.5 text-xs text-muted font-medium">
                    <CheckCircle2 className="w-4 h-4 text-[var(--down)]" /> 今日已完成一轮做T
                  </div>
                ) : (
                  <SlideConfirmButton
                    tone="sell"
                    disabled={!online || p.sell_qty <= 0}
                    label={`T卖 ${p.sell_qty} 股 (${p.ratio}%)`}
                    onConfirm={async () => {
                      const d = await postJson<{ ok: boolean; sell_qty?: number; msg?: string }>('api/web/operator/sell', { account, symbol: p.symbol });
                      if (d.ok) {
                        beep();
                        toast.success(`已下发 T卖 ${d.sell_qty ?? p.sell_qty} 股`);
                      } else toast.error(d.msg || 'T卖失败');
                      void refetchPos();
                      void refetchRec();
                      void refetchPerf();
                    }}
                  />
                )}
              </div>
            );
          })
        )}

        {/* Today's Rounds */}
        <div className="pt-2">
          <h3 className="text-xs font-semibold text-muted px-1 mb-2">今日做T记录 ({records.length})</h3>
          {records.length === 0 ? (
            <div className="text-center text-xs text-faint py-6">今日暂无做T记录</div>
          ) : (
            <div className="space-y-1.5">
              {records.map((r, i) => {
                const done = r.status === 'done';
                return (
                  <div key={i} className="bg-[var(--surface)] border border-[var(--border)] rounded-[10px] px-3 py-2 text-xs flex items-center justify-between gap-2">
                    <div>
                      <div><b className="font-num">{(r.symbol || '').split('.')[0]}</b> <span className="text-muted">{r.name || ''}</span></div>
                      <div className="font-num text-[11px] text-faint mt-0.5">
                        卖 @{fmtNum(r.sell_price)} × {r.sell_qty}
                        {done && r.buy_price != null ? ` → 买 @${fmtNum(r.buy_price)}` : ''}
                      </div>
                    </div>
                    <div className="text-right">
                      {done ? (
                        <div className={cn('font-num font-bold', pnlClass(r.pnl))}>{fmtSigned(r.pnl)}</div>
                      ) : (
                        <Badge tone="warn">待买回</Badge>
                      )}
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>
      </main>
      <SymbolChartDrawer />
    </div>
  );
};
