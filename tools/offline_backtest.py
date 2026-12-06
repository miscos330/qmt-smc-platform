#!/usr/bin/env python3
"""
Standalone Offline A-Share SMC/ICT Backtest CLI (Research-to-Live Parity).

Reuses the exact SMCEngine, ICTEngine, and normalize_order_qty() from
client/xbysmc_client.py without requiring a running QMT terminal.

Models realistic A-share trading rules:
  - T+1 settlement (cannot sell shares bought on the same calendar day)
  - Board lot normalization (STAR 688/689 min 200 shares buy, others 100-share lots, odd-lot full close)
  - Commission (default 0.025%, min 5 RMB) + Stamp Tax (0.05% sell-only) + Slippage (bps)

Usage:
  python tools/offline_backtest.py --csv path/to/600519.csv --symbol 600519.SH --capital 500000
  python tools/offline_backtest.py --csv bars.csv --symbol 688981.SH --json-out result.json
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
                bars.append({"ts": ts, "day": day, "open": o, "high": h, "low": l, "close": c, "volume": v})
    bars.sort(key=lambda b: b["ts"])
    return bars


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
) -> dict:
    if mod is None:
        mod = load_client_module()

    smc = mod.SMCEngine()
    ict = mod.ICTEngine()

    cash = float(initial_capital)
    qty = 0
    avg_cost = 0.0
    buy_day = ""
    stop_price = 0.0
    total_fee = 0.0
    trades = []
    round_pnls = []

    peak_nav = initial_capital
    max_dd = 0.0
    atr_val = 0.0
    tr_sum = 0.0
    closes = []

    for i, b in enumerate(bars):
        o, h, l, c, ts, day = b["open"], b["high"], b["low"], b["close"], b["ts"], b["day"]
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

        smc.update(o, h, l, c, ts)
        ict.update(o, h, l, c, ts)

        smc_evs = list(getattr(smc, "_trade_events", []) or [])
        ict_evs = list(getattr(ict, "last_events", []) or [])

        bull_sig = any(getattr(e, "is_bull", lambda: False)() for e in ict_evs) or any(
            getattr(e, "kind", None) in (mod.EV_BULL_BOS, mod.EV_BULL_CHOCH) for e in smc_evs
        )
        bear_sig = any(not getattr(e, "is_bull", lambda: True)() for e in ict_evs) or any(
            getattr(e, "kind", None) in (mod.EV_BEAR_BOS, mod.EV_BEAR_CHOCH) for e in smc_evs
        )

        # Warmup first 25 bars
        if i >= 25:
            # T+1 check for exit
            if qty > 0 and day > buy_day:
                hit_stop = stop_price > 0 and l <= stop_price
                if hit_stop or bear_sig:
                    raw_px = stop_price if hit_stop else c
                    fill_px = raw_px * (1.0 - slippage_bps / 10_000.0)
                    notional = fill_px * qty
                    comm = max(min_commission, notional * commission_rate)
                    tax = notional * stamp_tax_rate
                    fee = comm + tax
                    pnl = (fill_px - avg_cost) * qty - fee
                    cash += notional - fee
                    total_fee += fee
                    round_pnls.append(pnl)
                    trades.append({
                        "day": day, "side": "sell", "qty": qty,
                        "price": round(fill_px, 4), "fee": round(fee, 2),
                        "pnl": round(pnl, 2), "reason": "atr_stop" if hit_stop else "struct_bear",
                    })
                    qty = 0; avg_cost = 0.0; stop_price = 0.0
                elif atr_val > 0:
                    stop_price = max(stop_price, c - atr_val * atr_mult)

            if qty == 0 and bull_sig and ma_fast >= ma_slow:
                fill_px = c * (1.0 + slippage_bps / 10_000.0)
                budget = cash * 0.98
                raw_shares = int(budget / fill_px)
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

        nav = cash + qty * c
        if nav > peak_nav:
            peak_nav = nav
        if peak_nav > 0:
            dd = (nav - peak_nav) / peak_nav
            if dd < max_dd:
                max_dd = dd

    final_nav = cash + (qty * bars[-1]["close"] if bars and qty > 0 else 0.0)
    wins = [p for p in round_pnls if p > 0]
    losses = [abs(p) for p in round_pnls if p < 0]
    pf = (sum(wins) / sum(losses)) if losses else (float("inf") if wins else 0.0)
    ret = (final_nav - initial_capital) / initial_capital if initial_capital > 0 else 0.0

    return {
        "symbol": symbol,
        "bars": len(bars),
        "initial_capital": round(initial_capital, 2),
        "final_nav": round(final_nav, 2),
        "total_return_pct": round(ret * 100.0, 2),
        "max_drawdown_pct": round(max_dd * 100.0, 2),
        "round_trips": len(round_pnls),
        "wins": len(wins),
        "win_rate_pct": round((len(wins) / len(round_pnls)) * 100.0, 2) if round_pnls else 0.0,
        "profit_factor": None if math.isinf(pf) else round(pf, 3),
        "total_fee": round(total_fee, 2),
        "open_qty": qty,
        "trades": trades,
    }


def main() -> int:
    ap = argparse.ArgumentParser(description="Offline A-share SMC/ICT Backtest CLI")
    ap.add_argument("--csv", required=True, help="CSV file with date/timestamp,open,high,low,close,volume")
    ap.add_argument("--symbol", default="600519.SH", help="A-share symbol (e.g. 600519.SH, 688981.SH)")
    ap.add_argument("--capital", type=float, default=500_000.0)
    ap.add_argument("--slippage-bps", type=float, default=5.0)
    ap.add_argument("--atr-mult", type=float, default=2.0)
    ap.add_argument("--json-out", default="", help="Optional path to save full JSON result")
    args = ap.parse_args()

    bars = load_csv_bars(args.csv)
    if len(bars) < 30:
        print(f"Not enough valid bars ({len(bars)}); need >= 30.", file=sys.stderr)
        return 2
    res = run_backtest(bars, args.symbol, initial_capital=args.capital, slippage_bps=args.slippage_bps, atr_mult=args.atr_mult)
    summary = {k: v for k, v in res.items() if k != "trades"}
    print(json.dumps(summary, ensure_ascii=False, indent=2))
    if args.json_out:
        with open(args.json_out, "w", encoding="utf-8") as f:
            json.dump(res, f, ensure_ascii=False, indent=2)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
