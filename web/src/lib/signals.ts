import { sigSortKey } from './format';
import type { SignalRow } from './types';

export const MARKET_INDEX_SYMBOL = '000001.SH';

export interface SignalGates {
  stock_d1: boolean;
  mkt_d1: boolean;
  mkt_buyable: boolean;
  ma: boolean;
  posSize: number;
  useRatio: number;
  addOn: boolean;
}

export const DEFAULT_SIGNAL_GATES: SignalGates = {
  stock_d1: false,
  mkt_d1: true,
  mkt_buyable: true,
  ma: true,
  posSize: 5,
  useRatio: 100,
  addOn: false,
};

export type BlockReasonKey =
  | 'bear_state'
  | 'mkt_wait'
  | 'ma'
  | 'dma'
  | 'm15'
  | 'dangling'
  | 'dup'
  | 'nofund';

export interface BlockReasonMeta {
  key: BlockReasonKey;
  label: string;
  short: string;
  color: string;
  bg: string;
  border: string;
}

export const BLOCK_REASON_META: Record<BlockReasonKey, BlockReasonMeta> = {
  bear_state: {
    key: 'bear_state',
    label: '个股看跌期拦截',
    short: '看跌期',
    color: '#94a3b8',
    bg: 'rgba(148,163,184,0.14)',
    border: 'rgba(148,163,184,0.34)',
  },
  mkt_wait: {
    key: 'mkt_wait',
    label: '大盘风控闸拦截',
    short: '大盘闸',
    color: '#f59e0b',
    bg: 'rgba(245,158,11,0.14)',
    border: 'rgba(245,158,11,0.36)',
  },
  ma: {
    key: 'ma',
    label: '60m 均线拦截',
    short: '60m均线',
    color: '#c084fc',
    bg: 'rgba(192,132,252,0.14)',
    border: 'rgba(192,132,252,0.36)',
  },
  dma: {
    key: 'dma',
    label: '日图均线拦截',
    short: '日均线',
    color: '#22d3ee',
    bg: 'rgba(34,211,238,0.14)',
    border: 'rgba(34,211,238,0.36)',
  },
  m15: {
    key: 'm15',
    label: '15m 确认拦截',
    short: '15m确认',
    color: '#fb923c',
    bg: 'rgba(251,146,60,0.14)',
    border: 'rgba(251,146,60,0.36)',
  },
  dangling: {
    key: 'dangling',
    label: '无持仓悬空卖出/调仓',
    short: '悬空无仓',
    color: '#818cf8',
    bg: 'rgba(129,140,248,0.14)',
    border: 'rgba(129,140,248,0.36)',
  },
  dup: {
    key: 'dup',
    label: '已持仓重复下单拦截',
    short: '重复下单',
    color: '#a1a1aa',
    bg: 'rgba(161,161,170,0.14)',
    border: 'rgba(161,161,170,0.34)',
  },
  nofund: {
    key: 'nofund',
    label: '总仓位满·无买入资金',
    short: '满仓无资',
    color: '#fb7185',
    bg: 'rgba(251,113,133,0.14)',
    border: 'rgba(251,113,133,0.36)',
  },
};

export function isMarketRow(o: Pick<SignalRow, 'symbol' | 'action'>): boolean {
  return o.symbol === MARKET_INDEX_SYMBOL || (o.action || '').startsWith('mkt_');
}

export function sigCategory(o: Pick<SignalRow, 'action' | 'reason'>): string {
  const a = o.action || '';
  const r = o.reason || '';
  if (a === 'mkt_bull') return '大盘看涨';
  if (a === 'mkt_bear') return '大盘看跌';
  if (a === 'mkt_buyable') return '大盘可买入';
  if (a === 'mkt_wait') return '大盘待入场';
  if (a === 'state_bull') return '看涨状态';
  if (a === 'state_bear') return '看跌状态';
  if (a === 'manual' || a === 'manual_buy' || a === 'manual_sell') return '人工买卖';
  if (a === 'dt_sell') return '自动做T卖出';
  if (a === 'dt_buy') return '自动做T买入';
  if (a === 'pending') return '待买入计划';
  if (a === 'take_profit') return r === 'tp_hit' ? '到价止盈' : '止盈';
  if (a === 'trail_stop') return '调整止损';
  if (a === 'stop_loss') {
    if (r === 'atr_stop') return 'ATR 移动止损';
    if (r === 'ma_stop') return '均线止损';
    if (r === 'sl_hit' || r === 'trend_line_stop') return '到价止损';
    return '止损';
  }
  if (a === 'entry') {
    const em: Record<string, string> = {
      swing_choch: '摆动信号入场',
      first_bos: '首次突破入场',
      trend_break: '趋势线突破入场',
      htf_swing: '大周期摆动入场',
      ict_ob_mss: 'ICT 订单块买入',
      ict_ma_mss: 'ICT 均线买入',
      ict_ob_bos: 'ICT OtoB 买入',
    };
    return em[r] || '开仓';
  }
  if (a === 'add') return '加仓';
  if (a === 'close') {
    if (r === 'ict_bear_exit') return 'ICT 离场';
    if (r === 'system_auto_stop') return '系统自动止损';
    if (r === 'manual_takeover_stop') return '接管止损离场';
    if (r === 'swing_exit') return '摆动离场';
    if (r === 'manual_bos_stop') return '盈利跟随止损';
    return '平仓';
  }
  return '策略买卖';
}

export function sideCn(s?: string): string {
  const map: Record<string, string> = { buy: '买', sell: '卖', adjust: '调整', hold: '—' };
  return (s && map[s]) || s || '—';
}

export interface ClassifiedSignal {
  row: SignalRow;
  blockReason: BlockReasonKey | null;
  isFlatten: boolean;
  roundPnl?: { pct: number; amt: number | null };
}

export interface FunnelStep {
  name: string;
  key: string;
  count: number;
  dropped: number;
}

export interface SignalStats {
  trips: number;
  wins: number;
  sumRet: number;
  realRet: number;
  floatRet: number;
  floatN: number;
  winRate: number;
  avgRet: number;
  held: number;
  totalBuyCandidates: number;
  executableBuys: number;
  blockedCounts: Record<BlockReasonKey, number>;
  funnel: FunnelStep[];
}

export interface CurvePoint {
  barTime: number;
  realCumPct: number;
  signalCumPct: number;
}

const THEO_PRINCIPAL = 1_000_000;

export function analyzeSignals(
  allRows: SignalRow[],
  gates: SignalGates,
  portfolioMode: boolean,
  livePriceBySym: Record<string, number | undefined> = {},
): {
  reasonMap: Map<SignalRow, BlockReasonKey>;
  flattenSet: Set<SignalRow>;
  closePnl: Map<SignalRow, { pct: number; amt: number | null }>;
  stats: SignalStats;
  curves: CurvePoint[];
} {
  const nonMkt = allRows.filter((r) => !isMarketRow(r));
  const mktTimeline = allRows
    .filter((r) => r.action === 'mkt_buyable' || r.action === 'mkt_wait')
    .slice()
    .sort((a, b) => sigSortKey(a.bar_time) - sigSortKey(b.bar_time));

  const mktStateAt = (bt: number): 'buyable' | 'wait' | null => {
    if (!mktTimeline.length) return null;
    const k = sigSortKey(bt);
    let st: 'buyable' | 'wait' | null = null;
    for (const m of mktTimeline) {
      if (sigSortKey(m.bar_time) <= k) st = m.action === 'mkt_buyable' ? 'buyable' : 'wait';
      else break;
    }
    return st;
  };

  // 1. Individual bear state gate
  const bearBlocked = new Set<SignalRow>();
  if (gates.stock_d1) {
    const bySym = groupBy(nonMkt, (r) => r.symbol);
    for (const rows of bySym.values()) {
      const asc = rows.slice().sort((a, b) => sigSortKey(a.bar_time) - sigSortKey(b.bar_time));
      let cur: 'bull' | 'bear' | null = null;
      for (const o of asc) {
        if (o.action === 'state_bull') cur = 'bull';
        else if (o.action === 'state_bear') cur = 'bear';
        else if (cur === 'bear' && isBuyAction(o)) bearBlocked.add(o);
      }
    }
  }

  // 2. Market buyable gate
  const mktBlocked = new Set<SignalRow>();
  if (gates.mkt_buyable && mktTimeline.length > 0) {
    for (const o of nonMkt) {
      if (isBuyAction(o) && mktStateAt(o.bar_time) === 'wait') mktBlocked.add(o);
    }
  }

  // 3. MA / DMA / M15 gate
  const maBlocked = new Map<SignalRow, 'ma' | 'dma' | 'm15'>();
  for (const o of nonMkt) {
    if (o.blocked_reason === 'ma' || o.blocked_reason === 'dma' || o.blocked_reason === 'm15') {
      maBlocked.set(o, o.blocked_reason);
    }
  }

  // 4. Portfolio allocation gate (dup / nofund)
  const portBlocked = new Map<SignalRow, 'dup' | 'nofund'>();
  const cap = gates.useRatio > 0 ? gates.useRatio : 100;
  const defSize = gates.posSize > 0 ? gates.posSize : 5;
  const byClient = groupBy(nonMkt, (r) => r.client_id || '');
  for (const rows of byClient.values()) {
    const asc = rows.slice().sort((a, b) => sigSortKey(a.bar_time) - sigSortKey(b.bar_time));
    const held = new Map<string, number>();
    let total = 0;
    for (const o of asc) {
      if (o.action === 'dt_buy' || o.action === 'dt_sell') continue;
      if (bearBlocked.has(o) || mktBlocked.has(o) || maBlocked.has(o)) continue;
      const isAdd = o.action === 'add';
      const isEntry = o.action === 'entry' || (o.action === 'manual' && o.side === 'buy');
      const isFull = isFullExit(o);
      const isPart = o.action === 'stop_loss' && o.reason === 'atr_stop';
      const sz = Number(o.qty_ratio) > 0 ? Number(o.qty_ratio) * 100 : defSize;
      if (isAdd || isEntry) {
        if (held.has(o.symbol)) {
          if (isAdd && gates.addOn) {
            if (total + sz > cap + 1e-6) portBlocked.set(o, 'nofund');
            else {
              held.set(o.symbol, (held.get(o.symbol) || 0) + sz);
              total += sz;
            }
          } else {
            portBlocked.set(o, 'dup');
          }
        } else if (total + sz > cap + 1e-6) {
          portBlocked.set(o, 'nofund');
        } else {
          held.set(o.symbol, sz);
          total += sz;
        }
      } else if (isFull) {
        const h = held.get(o.symbol);
        if (h !== undefined) {
          total -= h;
          held.delete(o.symbol);
        }
      } else if (isPart) {
        const h = held.get(o.symbol);
        if (h !== undefined) {
          const rel = Math.min(h, sz);
          held.set(o.symbol, h - rel);
          total -= rel;
        }
      }
    }
  }

  // 5. Dangling exits & trail_stop + flatten set + close PnL
  const reasonMap = new Map<SignalRow, BlockReasonKey>();
  const flattenSet = new Set<SignalRow>();
  const closePnl = new Map<SignalRow, { pct: number; amt: number | null }>();

  const primaryBlock = (o: SignalRow, applyPort: boolean): BlockReasonKey | null => {
    if (bearBlocked.has(o)) return 'bear_state';
    if (mktBlocked.has(o)) return 'mkt_wait';
    const ma = maBlocked.get(o);
    if (ma) return ma;
    if (applyPort) {
      const pb = portBlocked.get(o);
      if (pb) return pb;
    }
    return null;
  };

  const bySym = groupBy(nonMkt, (r) => r.symbol);
  for (const rows of bySym.values()) {
    const asc = rows.slice().sort((a, b) => sigSortKey(a.bar_time) - sigSortKey(b.bar_time));
    let held = false;
    let theoBuys: Array<{ px: number; inv: number }> = [];
    for (const o of asc) {
      if (o.action === 'state_bull' || o.action === 'state_bear') continue;
      const pb = primaryBlock(o, portfolioMode);
      if (pb) {
        reasonMap.set(o, pb);
        continue;
      }
      if (isBuyAction(o)) {
        held = true;
        const px = Number(o.entry);
        if (px > 0) theoBuys.push({ px, inv: (Number(o.qty_ratio) || 0) * THEO_PRINCIPAL });
      } else if (o.action === 'trail_stop') {
        if (!held) reasonMap.set(o, 'dangling');
      } else if (isSellAction(o)) {
        if (!held) {
          reasonMap.set(o, 'dangling');
        } else {
          const full = isFullExit(o) || o.action === 'dt_sell';
          if (full) {
            flattenSet.add(o);
            held = false;
            const px = Number(o.entry);
            if (px > 0 && theoBuys.length > 0) {
              let inv = 0;
              let amt = 0;
              let sp = 0;
              for (const b of theoBuys) {
                inv += b.inv;
                amt += b.inv * (px / b.px - 1);
                sp += b.px;
              }
              const pct = inv > 0 ? amt / inv : px / (sp / theoBuys.length) - 1;
              closePnl.set(o, { pct, amt: inv > 0 ? amt : null });
              theoBuys = [];
            }
          }
        }
      }
    }
  }

  // 6. Funnel counts across buy candidates
  const blockedCounts: Record<BlockReasonKey, number> = {
    bear_state: 0,
    mkt_wait: 0,
    ma: 0,
    dma: 0,
    m15: 0,
    dangling: 0,
    dup: 0,
    nofund: 0,
  };
  for (const r of reasonMap.values()) blockedCounts[r]++;

  const buyCandidates = nonMkt.filter(isBuyAction);
  let rem = buyCandidates.length;
  const fSteps: FunnelStep[] = [{ name: '原始买入信号', key: 'raw', count: rem, dropped: 0 }];
  const dropStage = (name: string, key: string, dropped: number) => {
    rem = Math.max(0, rem - dropped);
    fSteps.push({ name, key, count: rem, dropped });
  };
  const dropBear = buyCandidates.filter((o) => primaryBlock(o, true) === 'bear_state').length;
  const dropMkt = buyCandidates.filter((o) => primaryBlock(o, true) === 'mkt_wait').length;
  const dropMa = buyCandidates.filter((o) => {
    const k = primaryBlock(o, true);
    return k === 'ma' || k === 'dma';
  }).length;
  const dropM15 = buyCandidates.filter((o) => primaryBlock(o, true) === 'm15').length;
  const dropPort = buyCandidates.filter((o) => {
    const k = primaryBlock(o, true);
    return k === 'dup' || k === 'nofund';
  }).length;
  dropStage('通过个股D1', 'bear_state', dropBear);
  dropStage('通过大盘闸', 'mkt_wait', dropMkt);
  dropStage('通过均线闸', 'ma', dropMa);
  dropStage('通过15m确认', 'm15', dropM15);
  dropStage('最终可执行', 'port', dropPort);

  // 7. FIFO unit-return stats + dual comparison curves (real vs signal)
  const calcMode = (applyPort: boolean) => {
    let trips = 0;
    let wins = 0;
    let realRet = 0;
    let heldCount = 0;
    let floatRet = 0;
    let floatN = 0;
    const events: Array<{ barTime: number; ret: number }> = [];

    for (const [sym, rows] of bySym.entries()) {
      const asc = rows.slice().sort((a, b) => sigSortKey(a.bar_time) - sigSortKey(b.bar_time));
      const buys: number[] = [];
      let lastPx = 0;
      for (const o of asc) {
        if (o.action === 'state_bull' || o.action === 'state_bear' || o.action === 'trail_stop') continue;
        if (primaryBlock(o, applyPort)) continue;
        const px = Number(o.entry);
        if (!(px > 0)) continue;
        lastPx = px;
        if (isBuyAction(o) || o.action === 'dt_buy') {
          buys.push(px);
        } else if (isSellAction(o) && buys.length > 0) {
          const bp = buys.shift()!;
          const ret = (px - bp) / bp;
          trips++;
          if (ret > 0) wins++;
          realRet += ret;
          events.push({ barTime: o.bar_time, ret });
        }
      }
      if (buys.length > 0) {
        heldCount++;
        const cur = livePriceBySym[sym] ?? lastPx;
        if (cur > 0) {
          for (const bp of buys) {
            floatRet += (cur - bp) / bp;
            floatN++;
          }
        }
      }
    }
    events.sort((a, b) => sigSortKey(a.barTime) - sigSortKey(b.barTime));
    return { trips, wins, realRet, floatRet, floatN, held: heldCount, events };
  };

  const active = calcMode(portfolioMode);
  const realC = portfolioMode ? active : calcMode(true);
  const sigC = portfolioMode ? calcMode(false) : active;

  // Merge timeline points for dual curve comparison
  const allTimes = Array.from(new Set([...realC.events.map((e) => e.barTime), ...sigC.events.map((e) => e.barTime)])).sort(
    (a, b) => sigSortKey(a) - sigSortKey(b),
  );
  const realByT = new Map<number, number>();
  for (const e of realC.events) realByT.set(e.barTime, (realByT.get(e.barTime) || 0) + e.ret);
  const sigByT = new Map<number, number>();
  for (const e of sigC.events) sigByT.set(e.barTime, (sigByT.get(e.barTime) || 0) + e.ret);

  let rCum = 0;
  let sCum = 0;
  const curves: CurvePoint[] = allTimes.map((t) => {
    rCum += realByT.get(t) || 0;
    sCum += sigByT.get(t) || 0;
    return { barTime: t, realCumPct: Number((rCum * 100).toFixed(2)), signalCumPct: Number((sCum * 100).toFixed(2)) };
  });

  return {
    reasonMap,
    flattenSet,
    closePnl,
    stats: {
      trips: active.trips,
      wins: active.wins,
      sumRet: active.realRet + active.floatRet,
      realRet: active.realRet,
      floatRet: active.floatRet,
      floatN: active.floatN,
      winRate: active.trips ? active.wins / active.trips : 0,
      avgRet: active.trips ? active.realRet / active.trips : 0,
      held: active.held,
      totalBuyCandidates: buyCandidates.length,
      executableBuys: rem,
      blockedCounts,
      funnel: fSteps,
    },
    curves,
  };
}

function isBuyAction(o: SignalRow): boolean {
  return o.action === 'entry' || o.action === 'add' || (o.action === 'manual' && o.side === 'buy');
}

function isSellAction(o: SignalRow): boolean {
  return (
    o.action === 'close' ||
    o.action === 'stop_loss' ||
    o.action === 'take_profit' ||
    o.action === 'dt_sell' ||
    (o.action === 'manual' && o.side === 'sell')
  );
}

function isFullExit(o: SignalRow): boolean {
  return (
    o.action === 'close' ||
    (o.action === 'stop_loss' && o.reason !== 'atr_stop') ||
    o.action === 'take_profit' ||
    (o.action === 'manual' && o.side === 'sell')
  );
}

function groupBy<T>(arr: T[], keyFn: (x: T) => string): Map<string, T[]> {
  const m = new Map<string, T[]>();
  for (const item of arr) {
    const k = keyFn(item);
    const list = m.get(k);
    if (list) list.push(item);
    else m.set(k, [item]);
  }
  return m;
}
