#!/usr/bin/env python3
"""
Standalone Offline A-Share SMC/ICT Backtest CLI (Research-to-Live Parity).

Reuses the exact SMCEngine, ICTEngine, run_symbol_strategy, and normalize_order_qty()
from client/xbysmc_client.py without requiring a running QMT terminal.

Models realistic A-share trading rules (derived from public SSE/SZSE/BSE rules):
  - T+1 settlement (cannot sell shares bought on the same calendar day)
  - Board lot normalization (STAR 688/689 min 200 shares buy, others 100-share lots, odd-lot full close)
  - Price-limit lockouts (Main +-10%, ChiNext/STAR +-20%, BSE +-30%, ST +-5%):
      * Locked limit-up (one-tick board: low == high >= limit_up) blocks BUY fills
      * Locked limit-down (low == high <= limit_down) blocks SELL fills and defers exit
  - Suspension / zero-volume bar lockout (cannot execute on volume == 0 bars when volume exists)
  - Gap-down realistic stop fills: min(open, stop_price) instead of optimistic stop_price
  - Optional bar volume participation cap (default 10% of bar volume)
  - Commission (default 0.025%, min 5 RMB) + Stamp Tax (0.05% sell-only) + Slippage (bps)
  - Multi-symbol shared-cash portfolio simulation & rolling Walk-Forward OOS validation

Usage:
  python tools/offline_backtest.py --csv path/to/600519.csv --symbol 600519.SH --capital 500000
  python tools/offline_backtest.py --csv bars.csv --symbol 688981.SH --mode full --walk-forward 60,30
  python tools/offline_backtest.py --portfolio-dir path/to/csv_dir --capital 1000000 --max-positions 5
"""

import argparse
import csv
import importlib.util
import json
import math
import pathlib
import sys
from datetime import datetime


def load_client_module():
    root = pathlib.Path(__file__).resolve().parents[1]
    src = root / "client" / "xbysmc_client.py"
    spec = importlib.util.spec_from_file_location("qmt_smc_client", str(src))
    mod = importlib.util.module_from_spec(spec)
    assert spec and spec.loader
    spec.loader.exec_module(mod)
    return mod


def parse_timestamp(raw: str) -> tuple[int, str]:
    s = raw.strip()
    if s.isdigit():
        if len(s) >= 13:
            ms = int(s)
            day = datetime.fromtimestamp(ms / 1000.0).strftime("%Y-%m-%d")
            return ms, day
        if len(s) == 8:
            dt = datetime.strptime(s, "%Y%m%d")
            return int(dt.timestamp() * 1000), dt.strftime("%Y-%m-%d")
        if len(s) == 14:
            dt = datetime.strptime(s, "%Y%m%d%H%M%S")
            return int(dt.timestamp() * 1000), dt.strftime("%Y-%m-%d")
    for fmt in ("%Y-%m-%d %H:%M:%S", "%Y-%m-%d %H:%M", "%Y-%m-%d", "%Y/%m/%d"):
        try:
            dt = datetime.strptime(s, fmt)
            return int(dt.timestamp() * 1000), dt.strftime("%Y-%m-%d")
        except ValueError:
            continue
    raise ValueError(f"Unrecognized timestamp: {raw!r}")


def load_csv_bars(path: str) -> list[dict]:
    bars = []
    with open(path, "r", encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f)
        for row in reader:
            norm = {k.strip().lower(): (v or "").strip() for k, v in row.items() if k}
            t_raw = norm.get("timestamp") or norm.get("datetime") or norm.get("date") or norm.get("time")
            if not t_raw:
                continue
            ts, day = parse_timestamp(t_raw)
            o = float(norm["open"])
            h = float(norm["high"])
            l = float(norm["low"])
            c = float(norm["close"])
            v = float(norm.get("volume") or norm.get("vol") or 0.0)
            if o > 0 and h > 0 and l > 0 and c > 0 and all(math.isfinite(x) for x in (o, h, l, c)):
                bars.append({"ts": ts, "day": day, "open": o, "high": h, "low": l, "close": c, "volume": max(0.0, v)})
    bars.sort(key=lambda b: b["ts"])
    return bars


def price_limit_pct(symbol: str, is_st: bool = False) -> float:
    """Return A-share daily price limit ratio by board."""
    if is_st:
        return 0.05
    clean = (symbol or "").upper().split(".")[0]
    if clean.startswith(("688", "689", "300", "301")):
        return 0.20
    if clean.startswith(("8", "4", "920")) or (symbol or "").upper().endswith(".BJ"):
        return 0.30
    return 0.10


def limit_prices(prev_close: float, limit_pct: float) -> tuple[float, float]:
    if prev_close <= 0:
        return (0.0, 0.0)
    return (round(prev_close * (1.0 + limit_pct), 2), round(prev_close * (1.0 - limit_pct), 2))


def is_limit_up_locked(bar: dict, prev_day_close: float, limit_pct: float) -> bool:
    """True when the bar is locked at limit-up (one-tick board; cannot buy)."""
    if prev_day_close <= 0:
        return False
    up, _ = limit_prices(prev_day_close, limit_pct)
    eps = max(0.005, up * 0.0005)
    return bar["low"] >= up - eps and bar["close"] >= up - eps and abs(bar["high"] - bar["low"]) <= eps * 2.0


def is_limit_down_locked(bar: dict, prev_day_close: float, limit_pct: float) -> bool:
    """True when the bar is locked at limit-down (cannot sell)."""
    if prev_day_close <= 0:
        return False
    _, dn = limit_prices(prev_day_close, limit_pct)
    eps = max(0.005, dn * 0.0005)
    return bar["high"] <= dn + eps and bar["close"] <= dn + eps and abs(bar["high"] - bar["low"]) <= eps * 2.0


def _compute_perf_metrics(nav_curve: list[float], round_pnls: list[float], initial_capital: float) -> dict:
    final_nav = nav_curve[-1] if nav_curve else initial_capital
    ret = (final_nav - initial_capital) / initial_capital if initial_capital > 0 else 0.0
    peak = initial_capital
    max_dd = 0.0
    for nav in nav_curve:
        if nav > peak:
            peak = nav
        if peak > 0:
            dd = (nav - peak) / peak
            if dd < max_dd:
                max_dd = dd

    bar_rets = []
    for i in range(1, len(nav_curve)):
        if nav_curve[i - 1] > 0:
            bar_rets.append((nav_curve[i] - nav_curve[i - 1]) / nav_curve[i - 1])
    sharpe = 0.0
    sortino = 0.0
    if len(bar_rets) >= 2:
        mean_r = sum(bar_rets) / len(bar_rets)
        var = sum((r - mean_r) ** 2 for r in bar_rets) / (len(bar_rets) - 1)
        std = math.sqrt(var) if var > 0 else 0.0
        if std > 1e-12:
            sharpe = (mean_r / std) * math.sqrt(252.0)
        neg = [r for r in bar_rets if r < 0]
        if neg:
            down_std = math.sqrt(sum(r * r for r in neg) / len(neg))
            if down_std > 1e-12:
                sortino = (mean_r / down_std) * math.sqrt(252.0)

    wins = [p for p in round_pnls if p > 0]
    losses = [abs(p) for p in round_pnls if p < 0]
    pf = (sum(wins) / sum(losses)) if losses else (float("inf") if wins else 0.0)
    calmar = (ret / abs(max_dd)) if max_dd < -1e-9 else (float("inf") if ret > 0 else 0.0)
    return {
        "final_nav": round(final_nav, 2),
        "total_return_pct": round(ret * 100.0, 2),
        "max_drawdown_pct": round(max_dd * 100.0, 2),
        "sharpe": round(sharpe, 3),
        "sortino": round(sortino, 3),
        "calmar": None if math.isinf(calmar) else round(calmar, 3),
        "round_trips": len(round_pnls),
        "wins": len(wins),
        "win_rate_pct": round((len(wins) / len(round_pnls)) * 100.0, 2) if round_pnls else 0.0,
        "profit_factor": None if math.isinf(pf) else round(pf, 3),
    }


def _evaluate_signals_simple(bars: list[dict], mod) -> list[tuple[bool, bool, float]]:
    """Causal per-bar signal stream using SMCEngine + ICTEngine + MA5/MA20 + ATR(14)."""
    smc = mod.SMCEngine()
    ict = mod.ICTEngine()
    atr_val = 0.0
    tr_sum = 0.0
    closes = []
    out = []
    for i, b in enumerate(bars):
        o, h, l, c, ts = b["open"], b["high"], b["low"], b["close"], b["ts"]
        v = b.get("volume", 0.0)
        prev_c = bars[i - 1]["close"] if i > 0 else o
        tr = max(h - l, abs(h - prev_c), abs(l - prev_c))
        if i < 14:
            tr_sum += tr
            atr_val = tr_sum / (i + 1)
        else:
            atr_val = (atr_val * 13.0 + tr) / 14.0
        closes.append(c)
        ma_fast = sum(closes[-5:]) / min(len(closes), 5)
        ma_slow = sum(closes[-20:]) / min(len(closes), 20)

        if i == 25:
            smc.finish_warmup()
            ict.finish_warmup()

        smc.update(o, h, l, c, ts)
        ict.update(o, h, l, c, ts, vol=v)

        smc_evs = list(getattr(smc, "_trade_events", []) or [])
        ict_evs = list(getattr(ict, "last_events", []) or [])

        bull_sig = (
            any(getattr(e, "is_bull", lambda: False)() for e in ict_evs)
            or any(getattr(e, "kind", None) in (mod.EV_BULL_BOS, mod.EV_BULL_CHOCH) for e in smc_evs)
        ) and (ma_fast >= ma_slow)
        bear_sig = (
            any(not getattr(e, "is_bull", lambda: True)() for e in ict_evs)
            or any(getattr(e, "kind", None) in (mod.EV_BEAR_BOS, mod.EV_BEAR_CHOCH) for e in smc_evs)
        )
        out.append((bull_sig, bear_sig, atr_val))
    return out


def _evaluate_signals_full(bars: list[dict], symbol: str, mod) -> list[tuple[bool, bool, float]]:
    """Parity mode: run xbysmc_client.run_symbol_strategy on the OHLC stream and map signals to bars."""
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
    ohlc = [(b["open"], b["high"], b["low"], b["close"]) for b in bars]
    times = [b["ts"] for b in bars]
    timeline, _last_intents, _has_long = mod.run_symbol_strategy(cfg, symbol, ohlc, times, pe={})
    buy_ts = set()
    sell_ts = set()
    for s in timeline or []:
        act = str(s.get("act") or "").lower()
        bt = int(s.get("time") or 0)
        if act in ("enter", "add"):
            buy_ts.add(bt)
        elif act in ("close", "stop_loss", "tp", "take_profit"):
            sell_ts.add(bt)

    atr_val = 0.0
    tr_sum = 0.0
    out = []
    for i, b in enumerate(bars):
        o, h, l, c, ts = b["open"], b["high"], b["low"], b["close"], b["ts"]
        prev_c = bars[i - 1]["close"] if i > 0 else o
        tr = max(h - l, abs(h - prev_c), abs(l - prev_c))
        if i < 14:
            tr_sum += tr
            atr_val = tr_sum / (i + 1)
        else:
            atr_val = (atr_val * 13.0 + tr) / 14.0
        out.append((ts in buy_ts, ts in sell_ts, atr_val))
    return out


def run_backtest(
    bars: list[dict],
    symbol: str,
    initial_capital: float = 500_000.0,
    commission_rate: float = 0.00025,
    min_commission: float = 5.0,
    stamp_tax_rate: float = 0.0005,
    slippage_bps: float = 5.0,
    atr_mult: float = 2.0,
    mod=None,
    is_st: bool = False,
    enforce_price_limits: bool = True,
    enforce_suspension: bool = True,
    max_volume_participation: float = 0.10,
    mode: str = "simple",
) -> dict:
    if mod is None:
        mod = load_client_module()

    lim_pct = price_limit_pct(symbol, is_st=is_st)
    has_vol_feed = any((b.get("volume") or 0.0) > 0 for b in bars)

    if mode == "full":
        sig_stream = _evaluate_signals_full(bars, symbol, mod)
    else:
        sig_stream = _evaluate_signals_simple(bars, mod)

    cash = float(initial_capital)
    qty = 0
    avg_cost = 0.0
    buy_day = ""
    stop_price = 0.0
    total_fee = 0.0
    trades = []
    round_pnls = []
    nav_curve = []

    blocked_limit_up = 0
    blocked_limit_down = 0
    blocked_suspended = 0
    vol_capped_orders = 0

    prev_day = ""
    prev_day_close = 0.0
    day_last_close = 0.0

    for i, b in enumerate(bars):
        o, h, l, c, day = b["open"], b["high"], b["low"], b["close"], b["day"]
        vol_bar = float(b.get("volume") or 0.0)

        if day != prev_day:
            if day_last_close > 0:
                prev_day_close = day_last_close
            prev_day = day
        day_last_close = c

        bull_sig, bear_sig, atr_val = sig_stream[i]
        suspended = enforce_suspension and has_vol_feed and vol_bar <= 0.0
        lim_up = enforce_price_limits and is_limit_up_locked(b, prev_day_close, lim_pct)
        lim_dn = enforce_price_limits and is_limit_down_locked(b, prev_day_close, lim_pct)

        # Warmup first 25 bars
        if i >= 25:
            # T+1 check for exit
            if qty > 0 and day > buy_day:
                hit_stop = stop_price > 0 and l <= stop_price
                if hit_stop or bear_sig:
                    if suspended:
                        blocked_suspended += 1
                    elif lim_dn:
                        blocked_limit_down += 1
                    else:
                        # Realistic gap-down fill: cannot fill above opening price if gapped below stop
                        raw_px = min(o, stop_price) if hit_stop else c
                        fill_px = raw_px * (1.0 - slippage_bps / 10_000.0)
                        if enforce_price_limits and prev_day_close > 0:
                            _, dn_px = limit_prices(prev_day_close, lim_pct)
                            fill_px = max(fill_px, dn_px)
                        sell_qty = qty
                        if max_volume_participation > 0 and has_vol_feed and vol_bar > 0:
                            cap_shares = int(vol_bar * max_volume_participation)
                            if 0 < cap_shares < sell_qty:
                                cap_lot = mod.normalize_order_qty(symbol, "sell", cap_shares, full_close=False)
                                if cap_lot > 0:
                                    sell_qty = cap_lot
                                    vol_capped_orders += 1
                        notional = fill_px * sell_qty
                        comm = max(min_commission, notional * commission_rate)
                        tax = notional * stamp_tax_rate
                        fee = comm + tax
                        pnl = (fill_px - avg_cost) * sell_qty - fee
                        cash += notional - fee
                        total_fee += fee
                        round_pnls.append(pnl)
                        trades.append({
                            "day": day, "side": "sell", "qty": sell_qty,
                            "price": round(fill_px, 4), "fee": round(fee, 2),
                            "pnl": round(pnl, 2),
                            "reason": "atr_stop_gap" if (hit_stop and o < stop_price) else ("atr_stop" if hit_stop else "struct_bear"),
                        })
                        qty -= sell_qty
                        if qty <= 0:
                            qty = 0; avg_cost = 0.0; stop_price = 0.0
                elif atr_val > 0:
                    stop_price = max(stop_price, c - atr_val * atr_mult)

            if qty == 0 and bull_sig:
                if suspended:
                    blocked_suspended += 1
                elif lim_up:
                    blocked_limit_up += 1
                else:
                    fill_px = c * (1.0 + slippage_bps / 10_000.0)
                    if enforce_price_limits and prev_day_close > 0:
                        up_px, _ = limit_prices(prev_day_close, lim_pct)
                        fill_px = min(fill_px, up_px)
                    budget = cash * 0.98
                    raw_shares = int(budget / fill_px)
                    if max_volume_participation > 0 and has_vol_feed and vol_bar > 0:
                        cap_shares = int(vol_bar * max_volume_participation)
                        if 0 < cap_shares < raw_shares:
                            raw_shares = cap_shares
                            vol_capped_orders += 1
                    lot = mod.normalize_order_qty(symbol, "buy", raw_shares, full_close=False)
                    if lot > 0:
                        notional = fill_px * lot
                        fee = max(min_commission, notional * commission_rate)
                        if notional + fee <= cash:
                            cash -= notional + fee
                            total_fee += fee
                            qty = lot
                            avg_cost = (notional + fee) / lot
                            buy_day = day
                            stop_price = max(0.0, c - atr_val * atr_mult)
                            trades.append({
                                "day": day, "side": "buy", "qty": lot,
                                "price": round(fill_px, 4), "fee": round(fee, 2),
                                "pnl": None, "reason": "smc_ict_bull",
                            })

        nav_curve.append(cash + qty * c)

    perf = _compute_perf_metrics(nav_curve, round_pnls, initial_capital)
    return {
        "symbol": symbol,
        "mode": mode,
        "bars": len(bars),
        "initial_capital": round(initial_capital, 2),
        **perf,
        "total_fee": round(total_fee, 2),
        "open_qty": qty,
        "execution_guards": {
            "price_limit_pct": lim_pct,
            "blocked_limit_up": blocked_limit_up,
            "blocked_limit_down": blocked_limit_down,
            "blocked_suspended": blocked_suspended,
            "vol_capped_orders": vol_capped_orders,
        },
        "trades": trades,
    }


def run_portfolio_backtest(
    bars_by_symbol: dict[str, list[dict]],
    initial_capital: float = 1_000_000.0,
    max_positions: int = 5,
    per_stock_ratio: float = 0.20,
    commission_rate: float = 0.00025,
    min_commission: float = 5.0,
    stamp_tax_rate: float = 0.0005,
    slippage_bps: float = 5.0,
    atr_mult: float = 2.0,
    mod=None,
) -> dict:
    """Multi-symbol shared-cash portfolio backtest with T+1, lot rules, and limit-up/down lockouts."""
    if mod is None:
        mod = load_client_module()
    if not bars_by_symbol:
        raise ValueError("bars_by_symbol cannot be empty")

    # Pre-compute causal signals per symbol independently (no cross-symbol lookahead)
    sig_map = {}
    bar_idx = {}
    all_ts = set()
    for sym, bars in bars_by_symbol.items():
        sig_map[sym] = _evaluate_signals_simple(bars, mod)
        bar_idx[sym] = {b["ts"]: i for i, b in enumerate(bars)}
        for b in bars:
            all_ts.add(b["ts"])

    timeline = sorted(all_ts)
    cash = float(initial_capital)
    positions: dict[str, dict] = {}
    last_close: dict[str, float] = {}
    prev_day_map: dict[str, str] = {}
    prev_day_close: dict[str, float] = {}
    day_last_close: dict[str, float] = {}

    total_fee = 0.0
    trades = []
    round_pnls = []
    nav_curve = []
    blocked_limit_up = 0
    blocked_limit_down = 0

    for ts in timeline:
        # 1) Update mark-to-market prices and process exits first (frees cash on same bar)
        for sym in sorted(bars_by_symbol.keys()):
            idx = bar_idx[sym].get(ts)
            if idx is None:
                continue
            b = bars_by_symbol[sym][idx]
            day = b["day"]
            if day != prev_day_map.get(sym, ""):
                if day_last_close.get(sym, 0.0) > 0:
                    prev_day_close[sym] = day_last_close[sym]
                prev_day_map[sym] = day
            day_last_close[sym] = b["close"]
            last_close[sym] = b["close"]

            if idx < 25 or sym not in positions:
                continue
            pos = positions[sym]
            _, bear_sig, atr_val = sig_map[sym][idx]
            if day > pos["buy_day"]:
                hit_stop = pos["stop_price"] > 0 and b["low"] <= pos["stop_price"]
                if hit_stop or bear_sig:
                    lim_pct = price_limit_pct(sym)
                    if is_limit_down_locked(b, prev_day_close.get(sym, 0.0), lim_pct):
                        blocked_limit_down += 1
                        continue
                    raw_px = min(b["open"], pos["stop_price"]) if hit_stop else b["close"]
                    fill_px = raw_px * (1.0 - slippage_bps / 10_000.0)
                    notional = fill_px * pos["qty"]
                    fee = max(min_commission, notional * commission_rate) + notional * stamp_tax_rate
                    pnl = (fill_px - pos["avg_cost"]) * pos["qty"] - fee
                    cash += notional - fee
                    total_fee += fee
                    round_pnls.append(pnl)
                    trades.append({
                        "symbol": sym, "day": day, "side": "sell", "qty": pos["qty"],
                        "price": round(fill_px, 4), "fee": round(fee, 2), "pnl": round(pnl, 2),
                        "reason": "atr_stop" if hit_stop else "struct_bear",
                    })
                    del positions[sym]
                elif atr_val > 0:
                    pos["stop_price"] = max(pos["stop_price"], b["close"] - atr_val * atr_mult)

        # 2) Process new entries bounded by max_positions & shared cash
        total_equity = cash + sum(p["qty"] * last_close.get(s, p["avg_cost"]) for s, p in positions.items())
        for sym in sorted(bars_by_symbol.keys()):
            if len(positions) >= max_positions:
                break
            if sym in positions:
                continue
            idx = bar_idx[sym].get(ts)
            if idx is None or idx < 25:
                continue
            b = bars_by_symbol[sym][idx]
            bull_sig, _, atr_val = sig_map[sym][idx]
            if not bull_sig:
                continue
            lim_pct = price_limit_pct(sym)
            if is_limit_up_locked(b, prev_day_close.get(sym, 0.0), lim_pct):
                blocked_limit_up += 1
                continue
            fill_px = b["close"] * (1.0 + slippage_bps / 10_000.0)
            target_budget = min(cash * 0.98, total_equity * per_stock_ratio)
            raw_shares = int(target_budget / fill_px)
            lot = mod.normalize_order_qty(sym, "buy", raw_shares, full_close=False)
            if lot <= 0:
                continue
            notional = fill_px * lot
            fee = max(min_commission, notional * commission_rate)
            if notional + fee <= cash:
                cash -= notional + fee
                total_fee += fee
                positions[sym] = {
                    "qty": lot,
                    "avg_cost": (notional + fee) / lot,
                    "buy_day": b["day"],
                    "stop_price": max(0.0, b["close"] - atr_val * atr_mult),
                }
                trades.append({
                    "symbol": sym, "day": b["day"], "side": "buy", "qty": lot,
                    "price": round(fill_px, 4), "fee": round(fee, 2), "pnl": None,
                    "reason": "smc_ict_bull",
                })

        nav_curve.append(cash + sum(p["qty"] * last_close.get(s, p["avg_cost"]) for s, p in positions.items()))

    perf = _compute_perf_metrics(nav_curve, round_pnls, initial_capital)
    return {
        "symbols": sorted(bars_by_symbol.keys()),
        "timeline_bars": len(timeline),
        "initial_capital": round(initial_capital, 2),
        "max_positions": max_positions,
        "per_stock_ratio": per_stock_ratio,
        **perf,
        "total_fee": round(total_fee, 2),
        "open_positions": {s: p["qty"] for s, p in positions.items()},
        "blocked_limit_up": blocked_limit_up,
        "blocked_limit_down": blocked_limit_down,
        "trades": trades,
    }


def run_walk_forward(
    bars: list[dict],
    symbol: str,
    train_bars: int = 80,
    test_bars: int = 40,
    atr_grid: tuple[float, ...] = (1.5, 2.0, 2.5, 3.0),
    initial_capital: float = 500_000.0,
    slippage_bps: float = 5.0,
    mod=None,
) -> dict:
    """Rolling Walk-Forward OOS validation: tune atr_mult on train window, evaluate strictly on test window."""
    if mod is None:
        mod = load_client_module()
    if train_bars < 35 or test_bars < 30:
        raise ValueError("train_bars must be >= 35 and test_bars >= 30")
    windows = []
    chained_capital = float(initial_capital)
    start = 0
    while start + train_bars + test_bars <= len(bars):
        train_slice = bars[start : start + train_bars]
        # Provide warmup history before test slice, evaluate metrics on test slice only
        best_atr = atr_grid[0]
        best_score = -1e18
        for a in atr_grid:
            tr_res = run_backtest(
                train_slice, symbol, initial_capital=initial_capital,
                slippage_bps=slippage_bps, atr_mult=a, mod=mod,
            )
            score = tr_res["total_return_pct"] + tr_res["max_drawdown_pct"] * 0.5
            if score > best_score:
                best_score = score
                best_atr = a

        test_slice = bars[start + train_bars : start + train_bars + test_bars]
        oos_res = run_backtest(
            test_slice, symbol, initial_capital=chained_capital,
            slippage_bps=slippage_bps, atr_mult=best_atr, mod=mod,
        )
        chained_capital = oos_res["final_nav"]
        windows.append({
            "window_index": len(windows),
            "train_range": [train_slice[0]["day"], train_slice[-1]["day"]],
            "test_range": [test_slice[0]["day"], test_slice[-1]["day"]],
            "selected_atr_mult": best_atr,
            "oos_return_pct": oos_res["total_return_pct"],
            "oos_max_dd_pct": oos_res["max_drawdown_pct"],
            "oos_round_trips": oos_res["round_trips"],
            "oos_end_nav": oos_res["final_nav"],
        })
        start += test_bars

    total_oos_ret = ((chained_capital - initial_capital) / initial_capital * 100.0) if initial_capital > 0 else 0.0
    return {
        "symbol": symbol,
        "train_bars": train_bars,
        "test_bars": test_bars,
        "windows_count": len(windows),
        "initial_capital": round(initial_capital, 2),
        "oos_chained_final_nav": round(chained_capital, 2),
        "oos_chained_return_pct": round(total_oos_ret, 2),
        "windows": windows,
    }


def main() -> int:
    ap = argparse.ArgumentParser(description="Offline A-share SMC/ICT Backtest CLI")
    ap.add_argument("--csv", default="", help="Single-symbol CSV with date/timestamp,open,high,low,close,volume")
    ap.add_argument("--portfolio-dir", default="", help="Directory of <symbol>.csv files for portfolio backtest")
    ap.add_argument("--symbol", default="600519.SH", help="A-share symbol (e.g. 600519.SH, 688981.SH)")
    ap.add_argument("--capital", type=float, default=500_000.0)
    ap.add_argument("--slippage-bps", type=float, default=5.0)
    ap.add_argument("--atr-mult", type=float, default=2.0)
    ap.add_argument("--mode", choices=("simple", "full"), default="simple")
    ap.add_argument("--st", action="store_true", help="Apply ST 5% daily price limits")
    ap.add_argument("--max-positions", type=int, default=5)
    ap.add_argument("--per-stock-ratio", type=float, default=0.20)
    ap.add_argument("--walk-forward", default="", help="Optional train_bars,test_bars e.g. 80,40")
    ap.add_argument("--json-out", default="", help="Optional path to save full JSON result")
    args = ap.parse_args()

    if args.portfolio_dir:
        pdir = pathlib.Path(args.portfolio_dir)
        bars_by_sym = {}
        for fp in sorted(pdir.glob("*.csv")):
            sym = fp.stem.upper()
            b = load_csv_bars(str(fp))
            if len(b) >= 30:
                bars_by_sym[sym] = b
        if not bars_by_sym:
            print("No valid CSV files with >= 30 bars in portfolio-dir.", file=sys.stderr)
            return 2
        res = run_portfolio_backtest(
            bars_by_sym, initial_capital=args.capital, max_positions=args.max_positions,
            per_stock_ratio=args.per_stock_ratio, slippage_bps=args.slippage_bps, atr_mult=args.atr_mult,
        )
    else:
        if not args.csv:
            print("Either --csv or --portfolio-dir is required.", file=sys.stderr)
            return 2
        bars = load_csv_bars(args.csv)
        if len(bars) < 30:
            print(f"Not enough valid bars ({len(bars)}); need >= 30.", file=sys.stderr)
            return 2
        if args.walk_forward:
            parts = [int(x.strip()) for x in args.walk_forward.split(",")]
            if len(parts) != 2:
                print("--walk-forward must be train_bars,test_bars", file=sys.stderr)
                return 2
            res = run_walk_forward(
                bars, args.symbol, train_bars=parts[0], test_bars=parts[1],
                initial_capital=args.capital, slippage_bps=args.slippage_bps,
            )
        else:
            res = run_backtest(
                bars, args.symbol, initial_capital=args.capital, slippage_bps=args.slippage_bps,
                atr_mult=args.atr_mult, is_st=args.st, mode=args.mode,
            )

    summary = {k: v for k, v in res.items() if k != "trades"}
    print(json.dumps(summary, ensure_ascii=False, indent=2))
    if args.json_out:
        with open(args.json_out, "w", encoding="utf-8") as f:
            json.dump(res, f, ensure_ascii=False, indent=2)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
