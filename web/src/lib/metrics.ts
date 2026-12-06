import type { EquityPoint, SymbolPnlRow } from './types';

export interface DrawdownSeriesPoint {
  barTime: number;
  nav: number;
  drawdownPct: number; // <= 0, e.g. -6.42 means -6.42%
}

export interface ExtendedQuantStats {
  series: DrawdownSeriesPoint[];
  maxDrawdownPct: number;
  maxDdDays: number;
  cagr: number | null;
  sortino: number | null;
  calmar: number | null;
  volatility: number | null;
  profitFactor: number | null;
}

/** Deduplicate equity ticks to end-of-day China calendar bars sorted ascending */
export function aggregateDailyEquity(points: EquityPoint[]): EquityPoint[] {
  const byDay = new Map<string, EquityPoint>();
  const sorted = (points || [])
    .filter((p) => Number.isFinite(Number(p.bar_time)) && Number(p.total_asset) > 0)
    .slice()
    .sort((a, b) => Number(a.bar_time) - Number(b.bar_time));
  for (const p of sorted) {
    const d = new Date(Number(p.bar_time) + 8 * 3600_000);
    const key = `${d.getUTCFullYear()}-${String(d.getUTCMonth() + 1).padStart(2, '0')}-${String(d.getUTCDate()).padStart(2, '0')}`;
    byDay.set(key, { bar_time: Number(p.bar_time), total_asset: Number(p.total_asset), pnl_total: p.pnl_total });
  }
  return Array.from(byDay.values());
}

/** Pure QuantStats-style analytics computed from equity curve & symbol realized P&L */
export function computeExtendedStats(rawPoints: EquityPoint[], symbols: SymbolPnlRow[] = []): ExtendedQuantStats {
  const daily = aggregateDailyEquity(rawPoints);
  const series: DrawdownSeriesPoint[] = [];
  let peak = 0;
  let maxDd = 0;
  let peakIdx = 0;
  let maxDdDays = 0;

  for (let i = 0; i < daily.length; i++) {
    const nav = daily[i].total_asset;
    if (nav >= peak) {
      peak = nav;
      peakIdx = i;
    }
    const dd = peak > 0 ? (nav - peak) / peak : 0;
    if (dd < maxDd) maxDd = dd;
    const dur = i - peakIdx;
    if (dd < 0 && dur > maxDdDays) maxDdDays = dur;
    series.push({
      barTime: daily[i].bar_time,
      nav,
      drawdownPct: Number((dd * 100).toFixed(2)),
    });
  }

  let cagr: number | null = null;
  let sortino: number | null = null;
  let calmar: number | null = null;
  let volatility: number | null = null;

  if (daily.length >= 2) {
    const rets: number[] = [];
    for (let i = 1; i < daily.length; i++) {
      const prev = daily[i - 1].total_asset;
      if (prev > 0) rets.push((daily[i].total_asset - prev) / prev);
    }
    if (rets.length >= 2) {
      const mean = rets.reduce((a, b) => a + b, 0) / rets.length;
      const variance = rets.reduce((a, r) => a + (r - mean) ** 2, 0) / (rets.length - 1);
      const sd = Math.sqrt(variance);
      volatility = sd * Math.sqrt(252);

      const negSq = rets.filter((r) => r < 0).reduce((a, r) => a + r * r, 0);
      const downDev = Math.sqrt(negSq / rets.length);
      if (downDev > 1e-9) {
        sortino = (mean / downDev) * Math.sqrt(252);
      }
    }

    const spanDays = Math.max(1, (daily[daily.length - 1].bar_time - daily[0].bar_time) / 86_400_000);
    const first = daily[0].total_asset;
    const last = daily[daily.length - 1].total_asset;
    if (first > 0 && last > 0 && spanDays >= 14) {
      cagr = Math.pow(last / first, 365 / spanDays) - 1;
      if (maxDd < -1e-6) {
        calmar = cagr / Math.abs(maxDd);
      }
    }
  }

  let profitFactor: number | null = null;
  if (symbols.length > 0) {
    let grossWin = 0;
    let grossLoss = 0;
    for (const s of symbols) {
      const v = Number(s.realized_pnl || 0);
      if (v > 0) grossWin += v;
      else if (v < 0) grossLoss += Math.abs(v);
    }
    if (grossLoss > 0) profitFactor = grossWin / grossLoss;
    else if (grossWin > 0) profitFactor = Infinity;
  }

  return {
    series,
    maxDrawdownPct: Number((maxDd * 100).toFixed(2)),
    maxDdDays,
    cagr,
    sortino,
    calmar,
    volatility,
    profitFactor,
  };
}
