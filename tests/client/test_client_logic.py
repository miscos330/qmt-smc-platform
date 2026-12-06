"""Pure-stdlib unit tests for QMT-SMC client (xbysmc_client.py).

Runs offline on Windows & Linux (Python 3.10+) with zero broker/QMT dependencies.
"""
import io
import os
import pathlib
import sys
import unittest
import contextlib

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
CLIENT_DIR = REPO_ROOT / "client"
sys.path.insert(0, str(CLIENT_DIR))

with contextlib.redirect_stdout(io.StringIO()):
    import xbysmc_client as qmt


class _FakeCfg:
    def __init__(self, params=None):
        self._p = dict(params or {})

    def p(self, key, default=None):
        return self._p.get(key, default)


class TestClientHygiene(unittest.TestCase):
    def test_pure_ascii_source(self):
        for fn in ("xbysmc_client.py", "probe_model.py"):
            raw = (CLIENT_DIR / fn).read_bytes()
            try:
                raw.decode("ascii")
            except UnicodeDecodeError as exc:
                self.fail(f"{fn} must stay pure ASCII for QMT GBK/UTF-8 paste safety: {exc}")

    def test_no_hardcoded_credentials(self):
        self.assertEqual(qmt.SERVER_ACCT, "")
        self.assertEqual(qmt.TRADING_PWD, "")
        self.assertEqual(qmt.ACCESS_KEY, "")
        self.assertEqual(qmt.JUNZHI_ACCID, "")


class TestBoardLotRules(unittest.TestCase):
    def test_main_board_buy_and_sell(self):
        self.assertEqual(qmt.normalize_order_qty("600519.SH", "buy", 99), 0)
        self.assertEqual(qmt.normalize_order_qty("600519.SH", "buy", 150), 100)
        self.assertEqual(qmt.normalize_order_qty("000333.SZ", "buy", 299), 200)
        self.assertEqual(qmt.normalize_order_qty("600519.SH", "sell", 150, full_close=False), 100)
        # Full close must preserve odd lots (<100 or remainder) so shares are never stranded
        self.assertEqual(qmt.normalize_order_qty("600519.SH", "sell", 35, full_close=True), 35)
        self.assertEqual(qmt.normalize_order_qty("600519.SH", "sell", 235, full_close=True), 235)

    def test_star_board_688_689_rules(self):
        self.assertEqual(qmt.normalize_order_qty("688981.SH", "buy", 100), 0)
        self.assertEqual(qmt.normalize_order_qty("688981.SH", "buy", 199), 0)
        self.assertEqual(qmt.normalize_order_qty("688981.SH", "buy", 200), 200)
        self.assertEqual(qmt.normalize_order_qty("688981.SH", "buy", 237), 237)
        self.assertEqual(qmt.normalize_order_qty("689009.SH", "buy", 199), 0)
        self.assertEqual(qmt.normalize_order_qty("689009.SH", "buy", 201), 201)
        self.assertEqual(qmt.normalize_order_qty("688981.SH", "sell", 15, full_close=False), 15)
        self.assertEqual(qmt.normalize_order_qty("688981.SH", "sell", 7, full_close=True), 7)

    def test_slice_qty_respects_star_min_and_odd_lot_close(self):
        star_lots = qmt._slice_qty(500, 1000.0, 200000.0, 10, code="688981.SH", side="buy")
        self.assertEqual(sum(star_lots), 500)
        self.assertTrue(all(x >= 200 for x in star_lots), f"STAR buy lot < 200: {star_lots}")

        sell_lots = qmt._slice_qty(535, 1000.0, 200000.0, 10, code="600519.SH", side="sell", full_close=True)
        self.assertEqual(sum(sell_lots), 535)


class TestComplianceAndChase(unittest.TestCase):
    def test_compliance_guard_limits_and_day_rollover(self):
        g = qmt.ComplianceGuard(per_sec_hard=3, daily_hard=5, cancel_ratio_hard=0.8,
                                max_single_amount=50000.0, dup_cooldown_sec=2.0)
        # Single-order notional fat-finger check
        ok, reason = g.allow_order("buy", "600519.SH", 1000.0, 100, now=100.0, day_str="20261206")
        self.assertFalse(ok)
        self.assertEqual(reason, "single_order_notional_limit")

        # Duplicate order cooldown
        ok, _ = g.allow_order("buy", "600519.SH", 10.0, 100, now=100.0, day_str="20261206")
        self.assertTrue(ok)
        g.record_order(now=100.0, day_str="20261206")
        ok, reason = g.allow_order("buy", "600519.SH", 10.0, 100, now=101.0, day_str="20261206")
        self.assertFalse(ok)
        self.assertEqual(reason, "duplicate_order_cooldown")

        # Per-second hard cap
        g.record_order(now=100.2, day_str="20261206")
        g.record_cancel(now=100.4, day_str="20261206")
        ok, reason = g.allow_order("buy", "000333.SZ", 10.0, 100, now=100.8, day_str="20261206")
        self.assertFalse(ok)
        self.assertEqual(reason, "per_sec_rate_limit")

        # Daily hard cap
        g.record_order(now=105.0, day_str="20261206")
        g.record_cancel(now=105.1, day_str="20261206")
        ok, reason = g.allow_order("buy", "000333.SZ", 10.0, 100, now=110.0, day_str="20261206")
        self.assertFalse(ok)
        self.assertEqual(reason, "daily_order_limit")

        # Day rollover resets counters
        ok, _ = g.allow_order("buy", "000333.SZ", 10.0, 100, now=200.0, day_str="20261207")
        self.assertTrue(ok)

        # Kill-switch blocks immediately
        g.kill_switched = True
        ok, reason = g.allow_order("sell", "000333.SZ", 10.0, 100, now=210.0, day_str="20261207")
        self.assertFalse(ok)
        self.assertEqual(reason, "kill_switched")

    def test_cancel_ratio_guard_on_chase(self):
        g = qmt.ComplianceGuard(per_sec_hard=150, daily_hard=18000, cancel_ratio_hard=0.80)
        for i in range(20):
            g.record_order(now=100.0 + i * 2.0, day_str="20261206")
        for i in range(16):
            g.record_cancel(now=200.0 + i * 2.0, day_str="20261206")
        # 16 / 20 = 0.80 -> block chase requote
        self.assertFalse(g.can_cancel_for_chase(now=300.0, day_str="20261206"))
        ok, reason = g.allow_order("buy", "600519.SH", 10.0, 100, is_chase_requote=True, now=300.0, day_str="20261206")
        self.assertFalse(ok)
        self.assertEqual(reason, "cancel_ratio_limit")

    def test_adaptive_chase_step_and_rv_check(self):
        self.assertEqual(qmt.compute_chase_step(3.0), 0.01)    # NOT fixed 0.10 (+3.33%)!
        self.assertEqual(qmt.compute_chase_step(100.0), 0.20)
        self.assertEqual(qmt.compute_chase_step(500.0), 1.00)
        self.assertEqual(qmt.compute_chase_step(100.0, _FakeCfg({"chase_tick": 0.05})), 0.05)

        self.assertTrue(qmt._passorder_rv_ok(None))
        self.assertTrue(qmt._passorder_rv_ok(0))
        self.assertTrue(qmt._passorder_rv_ok(42))
        self.assertFalse(qmt._passorder_rv_ok(-1))
        self.assertFalse(qmt._passorder_rv_ok(False))


class TestCommBackoffAndRegister(unittest.TestCase):
    def test_flush_breaks_on_first_failure_and_backs_off(self):
        c = qmt.Comm("127.0.0.1", 8899, "demo", "instance_pw", "key")
        c.buffer = [("/logs", {"i": i}) for i in range(50)]
        calls = []
        clock = [1000.0]

        def fail_post(ep, obj):
            calls.append(obj["i"])
            return None

        c.post = fail_post
        sent = c.flush(max_items=5, max_sec=1.5, now_fn=lambda: clock[0])
        self.assertEqual(sent, 0)
        self.assertEqual(calls, [0])              # MUST break on first failure, not attempt 50!
        self.assertEqual(len(c.buffer), 50)
        self.assertGreaterEqual(c._backoff_until, 1015.0)

        # Within backoff -> zero network calls
        clock[0] = 1010.0
        c.flush(max_items=5, now_fn=lambda: clock[0])
        self.assertEqual(calls, [0])

        # After recovery -> sends bounded max_items and resets streak
        clock[0] = 1020.0
        c.post = lambda ep, obj: {"ok": True}
        sent2 = c.flush(max_items=5, now_fn=lambda: clock[0])
        self.assertEqual(sent2, 5)
        self.assertEqual(c._fail_streak, 0)
        self.assertEqual(len(c.buffer), 45)

    def test_register_uses_instance_password(self):
        c = qmt.Comm("127.0.0.1", 8899, "acct1", "my-instance-secret", "ak")
        captured = {}

        def fake_req(ep, obj, signed=True):
            captured["obj"] = obj
            return 200, {"ok": True, "data": {"client_id": "cli_test"}}

        c._request = fake_req
        res = c.register()
        self.assertEqual(res["client_id"], "cli_test")
        self.assertEqual(captured["obj"]["trading_password"], "my-instance-secret")


class TestEnginesSmoke(unittest.TestCase):
    def test_smc_and_ict_engines_accept_bars(self):
        smc = qmt.SMCEngine()
        ict = qmt.ICTEngine()
        for i in range(60):
            base = 10.0 + (i % 7) * 0.25 + i * 0.03
            smc.update(base, base + 0.4, base - 0.3, base + 0.1, i * 3600000)
            ict.update(base, base + 0.4, base - 0.3, base + 0.1, i * 3600000)
        self.assertIsNotNone(smc)
        self.assertIsNotNone(ict)

    def test_build_bars_payload_exports_ohlcv_and_fvg(self):
        # Construct monotonic series with an explicit bullish 3-bar gap (low[i] > high[i-2])
        n = 40
        base_ms = 1764000000000
        opens, highs, lows, closes, vols, times = [], [], [], [], [], []
        for i in range(n):
            px = 10.0 + i * 0.05
            if i == 20:
                # Strong bullish displacement candle (large body, tiny wicks)
                opens.append(px)
                lows.append(px - 0.02)
                highs.append(px + 1.52)
                closes.append(px + 1.50)
            else:
                if i > 20:
                    px += 1.45
                opens.append(px)
                highs.append(px + 0.12)
                lows.append(px - 0.12)
                closes.append(px + 0.05)
            vols.append(10000 + i * 100)
            times.append(base_ms + i * 3600000)
        rec = {"open": opens, "high": highs, "low": lows, "close": closes, "volume": vols, "time": times}
        p = qmt.build_bars_payload("600519.SH", "60m", rec, name="Demo", req_id="req1")
        self.assertEqual(p["req_id"], "req1")
        self.assertEqual(p["symbol"], "600519.SH")
        self.assertEqual(len(p["bars"]), n)
        self.assertGreaterEqual(len(p["fvgs"]), 1)
        self.assertTrue(all(b["timestamp"] > 0 and b["close"] > 0 for b in p["bars"]))


if __name__ == "__main__":
    unittest.main()
