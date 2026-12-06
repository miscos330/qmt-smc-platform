import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';
import { analyzeSignals, DEFAULT_SIGNAL_GATES } from '../lib/signals';
import { computeExtendedStats } from '../lib/metrics';
import { boardOf, previewLotQty, sigTimeToMs } from '../lib/format';
import { clearCsrfToken, getCsrfToken, setCsrfToken } from '../lib/http';
import type { SignalRow } from '../lib/types';

describe('A-share board & lot rules', () => {
  it('classifies STAR/ChiNext/Main/BSE boards accurately', () => {
    expect(boardOf('688981.SH')).toBe('科创板');
    expect(boardOf('300750.SZ')).toBe('创业板');
    expect(boardOf('600519.SH')).toBe('沪市主板');
    expect(boardOf('000858.SZ')).toBe('深市主板');
    expect(boardOf('920001.BJ')).toBe('北交所');
  });

  it('normalizes STAR 200-share buy minimum and odd-lot full close', () => {
    expect(previewLotQty('688981.SH', 'buy', 199)).toBe(0);
    expect(previewLotQty('688981.SH', 'buy', 207)).toBe(207);
    expect(previewLotQty('688981.SH', 'sell', 85, true)).toBe(85);
    expect(previewLotQty('600519.SH', 'buy', 250)).toBe(200);
    expect(previewLotQty('600519.SH', 'sell', 55, true)).toBe(55);
  });

  it('converts YYYYMMDDHHMMSS bar_time to positive ms epoch', () => {
    const ms = sigTimeToMs(20261204103000);
    expect(ms).toBeGreaterThan(1_700_000_000_000);
  });
});

describe('SMC/ICT signal interception funnel & PnL engine', () => {
  it('classifies market-gate, MA, portfolio dup/nofund, and dangling exits cleanly', () => {
    const rows: SignalRow[] = [
      { symbol: '000001.SH', bar_time: 20261101100000, action: 'mkt_wait', side: 'hold' },
      { symbol: '600519.SH', client_id: 'c1', bar_time: 20261101103000, action: 'entry', side: 'buy', entry: 100, qty_ratio: 0.6 },
      { symbol: '600519.SH', client_id: 'c1', bar_time: 20261101140000, action: 'close', side: 'sell', entry: 98 },
      { symbol: '000001.SH', bar_time: 20261102093000, action: 'mkt_buyable', side: 'hold' },
      { symbol: '600519.SH', client_id: 'c1', bar_time: 20261102103000, action: 'entry', side: 'buy', entry: 100, qty_ratio: 0.6 },
      { symbol: '600519.SH', client_id: 'c1', bar_time: 20261102113000, action: 'entry', side: 'buy', entry: 102, qty_ratio: 0.3 }, // dup
      { symbol: '000858.SZ', client_id: 'c1', bar_time: 20261102133000, action: 'entry', side: 'buy', entry: 50, qty_ratio: 0.6 }, // nofund (>100%)
      { symbol: '300750.SZ', client_id: 'c1', bar_time: 20261102140000, action: 'entry', side: 'buy', entry: 200, blocked_reason: 'dma' },
      { symbol: '600519.SH', client_id: 'c1', bar_time: 20261103103000, action: 'close', side: 'sell', entry: 110 },
    ];

    const res = analyzeSignals(rows, { ...DEFAULT_SIGNAL_GATES, useRatio: 100, addOn: false }, true);
    expect(res.reasonMap.get(rows[1])).toBe('mkt_wait');
    expect(res.reasonMap.get(rows[2])).toBe('dangling');
    expect(res.reasonMap.get(rows[5])).toBe('dup');
    expect(res.reasonMap.get(rows[6])).toBe('nofund');
    expect(res.reasonMap.get(rows[7])).toBe('dma');
    expect(res.stats.trips).toBe(1);
    expect(res.stats.wins).toBe(1);
    expect(res.stats.realRet).toBeCloseTo(0.1, 4);
    expect(res.stats.totalBuyCandidates).toBe(5);
    expect(res.stats.executableBuys).toBe(1);
  });
});

describe('QuantStats extended drawdown & ratio metrics', () => {
  it('computes underwater drawdown, duration, and profit factor', () => {
    const day = 86_400_000;
    const base = Date.parse('2026-01-01T15:00:00+08:00');
    const navs = [100, 110, 120, 108, 102, 114, 125];
    const eq = navs.map((v, i) => ({ bar_time: base + i * day * 5, total_asset: v * 1000 }));
    const stats = computeExtendedStats(eq, [
      { symbol: '600519.SH', round_trips: 2, realized_pnl: 30000, total_pnl: 30000 },
      { symbol: '000858.SZ', round_trips: 1, realized_pnl: -10000, total_pnl: -10000 },
    ]);
    // Max DD from 120 -> 102 = -15%
    expect(stats.maxDrawdownPct).toBeCloseTo(-15.0, 2);
    expect(stats.maxDdDays).toBe(3);
    expect(stats.profitFactor).toBeCloseTo(3.0, 4);
    expect(stats.cagr).not.toBeNull();
    expect(stats.sortino).not.toBeNull();
  });
});

describe('CSRF token security invariant', () => {
  it('keeps CSRF strictly in module memory and never touches Web Storage in http.ts', () => {
    clearCsrfToken();
    expect(getCsrfToken()).toBe('');
    setCsrfToken('abc_xyz_token');
    expect(getCsrfToken()).toBe('abc_xyz_token');
    clearCsrfToken();

    const src = readFileSync(resolve(__dirname, '../lib/http.ts'), 'utf8');
    expect(src).not.toMatch(/localStorage|sessionStorage/);
  });
});
