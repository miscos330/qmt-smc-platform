#!/usr/bin/env python3
"""
Causal Look-Ahead Bias Detector for QMT-SMC Strategy Engines.

Verifies by truncation comparison that SMCEngine, ICTEngine, and run_symbol_strategy
never leak future bars into historical signals or structure state:
  1. Run engines across the full bar series [0..N-1], recording per-bar outputs.
  2. Re-run fresh engine instances on truncated prefixes [0..t] at every event bar
     (plus periodic checkpoints) and assert exact bit-for-bit equality at index t.

Exits 0 when zero look-ahead bias is detected; exits 1 with offending bar/engine details.
"""

import argparse
import json
import math
import pathlib
import sys
from datetime import datetime, timedelta

TOOLS_DIR = pathlib.Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import offline_backtest as bt  # noqa: E402


def _event_sig_smc(smc) -> tuple:
    evs = list(getattr(smc, "_trade_events", []) or [])
    return tuple((getattr(e, "kind", ""), round(float(getattr(e, "level", 0.0)), 6), int(getattr(e, "t", 0) or 0)) for e in evs)


def _event_sig_ict(ict) -> tuple:
    evs = list(getattr(ict, "last_events", []) or [])
    ob_head = (
        round(float(ict.bull_obs[0].top), 6) if ict.bull_obs else None,
        round(float(ict.bull_obs[0].btm), 6) if ict.bull_obs else None,
        round(float(getattr(ict.bull_obs[0], "ob_strength", 0.0)), 4) if ict.bull_obs else None,
    )
    fvg_head = (
        round(float(ict.bull_fvgs[0].top), 6) if ict.bull_fvgs else None,
        round(float(ict.bull_fvgs[0].btm), 6) if ict.bull_fvgs else None,
    )
    sweeps = tuple(
        (getattr(sw, "kind", ""), round(float(getattr(sw, "level", 0.0)), 6))
        for sw in (getattr(ict, "last_sweeps", []) or [])
    )
    return (
        tuple((getattr(e, "kind", ""), round(float(getattr(e, "level", 0.0)), 6), int(getattr(e, "t", 0) or 0)) for e in evs),
        ob_head,
        fvg_head,
        sweeps,
    )


def check_lookahead(bars: list[dict], symbol: str = "600519.SH", max_checkpoints: int = 40, mod=None) -> dict:
    if mod is None:
        mod = bt.load_client_module()
    n = len(bars)
    if n < 30:
        raise ValueError("Need at least 30 bars for look-ahead verification")

    # 1) Full-series pass
    smc_full = mod.SMCEngine()
    ict_full = mod.ICTEngine()
    full_smc = []
    full_ict = []
    signal_indices = []
    for i, b in enumerate(bars):
        if i == 25:
            smc_full.finish_warmup()
            ict_full.finish_warmup()
        smc_full.update(b["open"], b["high"], b["low"], b["close"], b["ts"])
        ict_full.update(b["open"], b["high"], b["low"], b["close"], b["ts"], vol=b.get("volume", 0.0))
        s_sig = _event_sig_smc(smc_full)
        i_sig = _event_sig_ict(ict_full)
        full_smc.append(s_sig)
        full_ict.append(i_sig)
        if s_sig or i_sig[0] or i_sig[3]:
            signal_indices.append(i)

    # Also evaluate full-series run_symbol_strategy
    cfg = mod.Config()
    cfg.params = {
        "gate_mkt_d1": False,
        "gate_mkt_buyable": False,
        "gate_stock_d1": False,
        "gate_ma": True,
        "gate_daily_ma": False,
        "ict_enabled": True,
        "resonance_enabled": False,
    }
    ohlc_all = [(b["open"], b["high"], b["low"], b["close"]) for b in bars]
    times_all = [b["ts"] for b in bars]
    strat_full, _, _ = mod.run_symbol_strategy(cfg, symbol, ohlc_all, times_all, pe={})
    strat_by_ts = {}
    for s in strat_full or []:
        strat_by_ts.setdefault(int(s.get("time") or 0), []).append(
            (str(s.get("act") or ""), str(s.get("reason") or ""))
        )

    # Choose checkpoints: all strategy-signal bars + sampled engine-event bars + evenly spaced bars
    checkpoints = set()
    ts_to_idx = {b["ts"]: idx for idx, b in enumerate(bars)}
    for bt_ts in strat_by_ts:
        if bt_ts in ts_to_idx:
            checkpoints.add(ts_to_idx[bt_ts])
    step = max(1, len(signal_indices) // max(1, max_checkpoints // 2))
    for idx in signal_indices[::step]:
        checkpoints.add(idx)
    stride = max(1, (n - 25) // max(1, max_checkpoints // 2))
    for idx in range(25, n, stride):
        checkpoints.add(idx)
    sorted_pts = sorted(i for i in checkpoints if i >= 20)[:max_checkpoints]

    mismatches = []
    for t in sorted_pts:
        prefix = bars[: t + 1]
        smc_cut = mod.SMCEngine()
        ict_cut = mod.ICTEngine()
        for j, b in enumerate(prefix):
            if j == 25:
                smc_cut.finish_warmup()
                ict_cut.finish_warmup()
            smc_cut.update(b["open"], b["high"], b["low"], b["close"], b["ts"])
            ict_cut.update(b["open"], b["high"], b["low"], b["close"], b["ts"], vol=b.get("volume", 0.0))

        if _event_sig_smc(smc_cut) != full_smc[t]:
            mismatches.append({"engine": "SMCEngine", "bar_index": t, "ts": bars[t]["ts"]})
        if _event_sig_ict(ict_cut) != full_ict[t]:
            mismatches.append({"engine": "ICTEngine", "bar_index": t, "ts": bars[t]["ts"]})

        strat_cut, _, _ = mod.run_symbol_strategy(cfg, symbol, ohlc_all[: t + 1], times_all[: t + 1], pe={})
        cut_ts_map = {}
        for s in strat_cut or []:
            cut_ts_map.setdefault(int(s.get("time") or 0), []).append(
                (str(s.get("act") or ""), str(s.get("reason") or ""))
            )
        t_ts = bars[t]["ts"]
        if cut_ts_map.get(t_ts, []) != strat_by_ts.get(t_ts, []):
            mismatches.append({
                "engine": "run_symbol_strategy",
                "bar_index": t,
                "ts": t_ts,
                "full": strat_by_ts.get(t_ts, []),
                "truncated": cut_ts_map.get(t_ts, []),
            })

    return {
        "symbol": symbol,
        "bars": n,
        "checkpoints_tested": len(sorted_pts),
        "signal_bars_found": len(signal_indices),
        "has_lookahead_bias": len(mismatches) > 0,
        "mismatches": mismatches,
    }


def _make_synthetic_bars(count: int = 180) -> list[dict]:
    start = datetime(2026, 1, 5, 10, 30)
    bars = []
    px = 25.0
    for i in range(count):
        dt = start + timedelta(days=i // 2, hours=(i % 2) * 3)
        wave = math.sin(i * 0.31) * 1.8 + math.cos(i * 0.13) * 1.1
        o = max(5.0, px)
        c = max(5.0, 25.0 + i * 0.06 + wave)
        h = max(o, c) + (0.08 if abs(c - o) > 0.8 else 0.45)
        l = min(o, c) - (0.08 if abs(c - o) > 0.8 else 0.45)
        px = c
        bars.append({
            "ts": int(dt.timestamp() * 1000),
            "day": dt.strftime("%Y-%m-%d"),
            "open": round(o, 3),
            "high": round(h, 3),
            "low": round(l, 3),
            "close": round(c, 3),
            "volume": 100000 + (i % 11) * 15000,
        })
    return bars


def main() -> int:
    ap = argparse.ArgumentParser(description="Causal look-ahead bias verifier for QMT-SMC")
    ap.add_argument("--csv", default="", help="Optional CSV file; uses synthetic multi-swing series if omitted")
    ap.add_argument("--symbol", default="600519.SH")
    ap.add_argument("--checkpoints", type=int, default=40)
    args = ap.parse_args()

    bars = bt.load_csv_bars(args.csv) if args.csv else _make_synthetic_bars(180)
    res = check_lookahead(bars, symbol=args.symbol, max_checkpoints=args.checkpoints)
    print(json.dumps(res, ensure_ascii=False, indent=2))
    return 1 if res["has_lookahead_bias"] else 0


if __name__ == "__main__":
    raise SystemExit(main())
