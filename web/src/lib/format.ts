import { clsx, type ClassValue } from 'clsx';
import { twMerge } from 'tailwind-merge';

export function cn(...inputs: ClassValue[]): string {
  return twMerge(clsx(inputs));
}

export function truthy(v: unknown): boolean {
  return v === true || v === 1 || v === '1' || v === 'true';
}

export function fmtNum(n: number | null | undefined, digits = 2): string {
  if (n === null || n === undefined || Number.isNaN(Number(n))) return '—';
  return Number(n).toLocaleString('zh-CN', {
    minimumFractionDigits: digits,
    maximumFractionDigits: digits,
  });
}

export function fmtMoney(n: number | null | undefined, compact = false, digits = 2): string {
  if (n === null || n === undefined || Number.isNaN(Number(n))) return '—';
  const v = Number(n);
  if (compact) {
    const abs = Math.abs(v);
    if (abs >= 1e8) return `${(v / 1e8).toFixed(2)}亿`;
    if (abs >= 1e4) return `${(v / 1e4).toFixed(2)}万`;
  }
  return fmtNum(v, digits);
}

export function fmtSigned(n: number | null | undefined, compact = false, digits = 2): string {
  if (n === null || n === undefined || Number.isNaN(Number(n))) return '—';
  const v = Number(n);
  const body = fmtMoney(Math.abs(v), compact, digits);
  return v > 0 ? `+${body}` : v < 0 ? `-${body}` : body;
}

export function fmtPct(ratio: number | null | undefined, signed = false, digits = 2): string {
  if (ratio === null || ratio === undefined || Number.isNaN(Number(ratio))) return '—';
  const v = Number(ratio) * 100;
  const prefix = signed && v > 0 ? '+' : '';
  return `${prefix}${v.toFixed(digits)}%`;
}

/** A-Share hard convention: positive = RED (up), negative = GREEN (down) */
export function pnlClass(n: number | null | undefined): string {
  if (n === null || n === undefined || Number.isNaN(Number(n))) return 'text-muted';
  const v = Number(n);
  if (v > 0) return 'text-up';
  if (v < 0) return 'text-down';
  return 'text-muted';
}

export function fmtTime(ms: number | null | undefined): string {
  if (!ms || Number(ms) <= 0) return '—';
  const d = new Date(Number(ms));
  if (Number.isNaN(d.getTime())) return '—';
  const pad = (x: number) => String(x).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
}

export function fmtClock(ms: number | null | undefined): string {
  if (!ms || Number(ms) <= 0) return '—';
  const d = new Date(Number(ms));
  if (Number.isNaN(d.getTime())) return '—';
  const pad = (x: number) => String(x).padStart(2, '0');
  return `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;
}

export function fmtShortClock(ms: number | null | undefined): string {
  if (!ms || Number(ms) <= 0) return '—';
  const d = new Date(Number(ms));
  if (Number.isNaN(d.getTime())) return '—';
  const pad = (x: number) => String(x).padStart(2, '0');
  return `${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

export function todayIso(): string {
  const d = new Date();
  const pad = (x: number) => String(x).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

/** signals.bar_time can be YYYYMMDD, YYYYMMDDHHMMSS, or ms epoch */
export function fmtSigTime(bt: number | null | undefined): string {
  const n = Math.trunc(Number(bt) || 0);
  if (n <= 0) return '—';
  const s = String(n);
  if (s.length >= 8 && s.length <= 14 && (s.startsWith('19') || s.startsWith('20'))) {
    const p = s.padEnd(14, '0');
    return `${p.slice(0, 4)}-${p.slice(4, 6)}-${p.slice(6, 8)} ${p.slice(8, 10)}:${p.slice(10, 12)}:${p.slice(12, 14)}`;
  }
  return fmtTime(n);
}

/** Coerce bar_time to ms-epoch for chart marker placement */
export function sigTimeToMs(bt: number | null | undefined): number {
  const n = Math.trunc(Number(bt) || 0);
  if (n <= 0) return 0;
  const s = String(n);
  if (s.length >= 8 && s.length <= 14 && (s.startsWith('19') || s.startsWith('20'))) {
    const p = s.padEnd(14, '0');
    const iso = `${p.slice(0, 4)}-${p.slice(4, 6)}-${p.slice(6, 8)}T${p.slice(8, 10)}:${p.slice(10, 12)}:${p.slice(12, 14)}+08:00`;
    const ms = Date.parse(iso);
    return Number.isFinite(ms) ? ms : 0;
  }
  return n;
}

export function sigSortKey(bt: number | null | undefined): number {
  const n = Math.trunc(Number(bt) || 0);
  const s = String(n);
  if (s.length === 8 && (s.startsWith('19') || s.startsWith('20'))) return n * 1_000_000;
  return n;
}

export function isStarBoard(symbol: string): boolean {
  const code = (symbol || '').trim().toUpperCase().split('.')[0];
  return code.startsWith('688') || code.startsWith('689');
}

export function boardOf(symbol: string): string {
  const s = (symbol || '').toUpperCase();
  const [code, ex = ''] = s.split('.');
  if (/^(688|689)/.test(code)) return '科创板';
  if (/^(300|301)/.test(code)) return '创业板';
  if (ex === 'BJ' || /^(8|4|92|43)/.test(code)) return '北交所';
  if (/^(60|68)/.test(code)) return '沪市主板';
  if (/^(000|001|002|003)/.test(code)) return '深市主板';
  return '—';
}

export function boardLimitPct(symbol: string): number {
  const b = boardOf(symbol);
  if (b === '科创板' || b === '创业板') return 0.2;
  if (b === '北交所') return 0.3;
  return 0.1;
}

/** Preview A-share lot normalization matching client/xbysmc_client.py */
export function previewLotQty(symbol: string, side: 'buy' | 'sell', rawShares: number, fullClose = false): number {
  const q = Math.floor(Math.max(0, rawShares));
  if (q <= 0) return 0;
  if (isStarBoard(symbol)) {
    if (side === 'buy') return q < 200 ? 0 : q;
    return fullClose ? q : q < 200 ? 0 : q;
  }
  if (side === 'sell' && fullClose) return q;
  return Math.floor(q / 100) * 100;
}

export function clientStatusCn(st?: string | null): string {
  const map: Record<string, string> = { online: '在线', offline: '离线', disabled: '停用' };
  return (st && map[st]) || st || '离线';
}

export function acctStatusCn(st?: string | null): string {
  const map: Record<string, string> = {
    active: '正常',
    frozen: '冻结',
    expired: '到期',
    disabled: '停用',
  };
  return (st && map[st]) || st || '正常';
}

export function originCn(o?: string | null): string {
  const map: Record<string, string> = {
    daily_t: '自动做T',
    manual: '人工',
    self: '策略',
    strategy: '策略',
    follow: '跟随',
    broker: '券商成交',
  };
  return (o && map[o]) || o || '策略';
}

export function orderStatusCn(st?: string | null): { label: string; tone: 'up' | 'down' | 'warn' | 'info' | 'muted' } {
  const k = (st || '').toLowerCase();
  if (k === 'filled') return { label: '已成', tone: 'up' };
  if (k === 'part_filled') return { label: '部成', tone: 'info' };
  if (k === 'submitted' || k === 'pending') return { label: '已报', tone: 'warn' };
  if (k === 'canceled' || k === 'cancelled') return { label: '已撤', tone: 'muted' };
  if (k === 'rejected' || k === 'failed') return { label: '废单', tone: 'down' };
  return { label: st || '—', tone: 'muted' };
}

export function noteCn(note?: string | null): string {
  if (!note) return '';
  const map: Record<string, string> = {
    manual: '人工操作',
    operator_t: '操作员做T',
    swing_choch: '摆动信号入场',
    first_bos: '首次突破入场',
    trend_break: '趋势线突破',
    ict_ob_mss: 'ICT 订单块底部',
    ict_ma_mss: 'ICT 均线共振',
    ict_ob_bos: 'ICT OtoB 突破',
    ict_bear_exit: 'ICT 看跌离场',
    atr_stop: 'ATR 移动止损',
    ma_stop: '均线止损',
    sl_hit: '触及止损位',
    tp_hit: '触及止盈位',
    system_auto_stop: '系统自动止损',
    manual_takeover_stop: '接管止损离场',
    swing_exit: '摆动离场',
    manual_bos_stop: '盈利跟随止损',
  };
  return map[note] || note;
}

export function planKindCn(k?: string | null): string {
  const map: Record<string, string> = {
    dfvg: '日图 FVG 回落',
    hfvg: '1H FVG 回落',
    ma50: 'MA50 回落',
    manual_confirm: '52周新高待确认',
    price: '到价条件单',
    star_sell: '流星线计划卖',
  };
  return (k && map[k]) || k || '';
}

export function planStatusCn(s?: string | null): string {
  const map: Record<string, string> = {
    pending: '等待中',
    confirm_wait: '待确认',
    filled: '已成交',
    cancelled: '已取消',
  };
  return (s && map[s]) || s || '';
}

export function exportCsv(filename: string, headers: string[], rows: Array<Array<unknown>>): void {
  const esc = (v: unknown) => {
    const s = v === null || v === undefined ? '' : String(v);
    if (/[",\r\n]/.test(s)) return `"${s.replace(/"/g, '""')}"`;
    return s;
  };
  const bom = '\uFEFF';
  const csv = bom + [headers.map(esc).join(','), ...rows.map((r) => r.map(esc).join(','))].join('\r\n');
  const blob = new Blob([csv], { type: 'text/csv;charset=utf-8;' });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  document.body.appendChild(a);
  a.click();
  setTimeout(() => {
    a.remove();
    URL.revokeObjectURL(url);
  }, 500);
}
