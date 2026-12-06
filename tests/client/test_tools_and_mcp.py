import importlib.util
import json
import math
import pathlib
import sys
import unittest
from datetime import datetime, timedelta

ROOT = pathlib.Path(__file__).resolve().parents[2]


def _load_mod(name: str, rel: str):
    path = ROOT / rel
    spec = importlib.util.spec_from_file_location(name, str(path))
    assert spec and spec.loader
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    spec.loader.exec_module(mod)
    return mod


class ReadOnlyMcpServerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.mcp = _load_mod("qmt_mcp_server", "mcp/qmt_mcp_server.py")

    def test_initialize_and_tools_list_strictly_read_only(self):
        dummy = self.mcp.QmtReadOnlyClient("http://127.0.0.1:1", "", "")
        init = self.mcp.handle_rpc({"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {}}, dummy)
        self.assertEqual(init["result"]["serverInfo"]["name"], "qmt-smc-readonly")

        listed = self.mcp.handle_rpc({"jsonrpc": "2.0", "id": 2, "method": "tools/list", "params": {}}, dummy)
        tools = listed["result"]["tools"]
        names = [t["name"] for t in tools]
        self.assertEqual(len(names), 6)
        self.assertIn("qmt_get_fleet_summary", names)
        self.assertIn("qmt_get_compliance", names)
        self.assertIn("qmt_get_market_bars", names)

        # Guarantee zero mutating / order-placement / kill-switch tools are exposed
        forbidden_tokens = ("place", "order", "cancel", "kill", "delete", "write", "update", "resume", "buy", "sell")
        for n in names:
            for tok in forbidden_tokens:
                self.assertNotIn(tok, n.lower(), f"Mutating token {tok!r} leaked into MCP tool {n!r}")

    def test_forbidden_tool_and_unknown_method_rejected(self):
        dummy = self.mcp.QmtReadOnlyClient("http://127.0.0.1:1", "", "")
        res = self.mcp.handle_rpc(
            {"jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {"name": "place_order", "arguments": {}}},
            dummy,
        )
        self.assertTrue(res["result"]["isError"])
        self.assertIn("Unknown or forbidden tool", res["result"]["content"][0]["text"])

        bad = self.mcp.handle_rpc({"jsonrpc": "2.0", "id": 4, "method": "tools/delete"}, dummy)
        self.assertEqual(bad["error"]["code"], -32601)

    def test_notification_returns_none(self):
        dummy = self.mcp.QmtReadOnlyClient("http://127.0.0.1:1", "", "")
        self.assertIsNone(self.mcp.handle_rpc({"jsonrpc": "2.0", "method": "notifications/initialized"}, dummy))


class OfflineBacktestCliTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.bt = _load_mod("offline_backtest", "tools/offline_backtest.py")
        cls.client_mod = cls.bt.load_client_module()

    def _make_bars(self, count: int = 120):
        start = datetime(2026, 1, 5, 10, 30)
        bars = []
        px = 50.0
        for i in range(count):
            # 2 bars per trading day to exercise intraday T+1 rule
            dt = start + timedelta(days=i // 2, hours=(i % 2) * 3)
            wave = math.sin(i * 0.28) * 2.5
            regime = (i * 0.25) if i < 70 else (70 * 0.25 - (i - 70) * 0.35)
            o = max(10.0, px + wave * 0.2)
            drift = 0.45 if i in (32, 33, 48, 49) else (-0.55 if i in (78, 79, 92) else 0.08 if i < 70 else -0.10)
            c = max(10.0, 50.0 + regime + wave + drift * 4.0)
            h = max(o, c) + (0.15 if abs(c - o) > 1.2 else 0.6)
            l = min(o, c) - (0.15 if abs(c - o) > 1.2 else 0.6)
            px = c
            bars.append({
                "ts": int(dt.timestamp() * 1000),
                "day": dt.strftime("%Y-%m-%d"),
                "open": round(o, 3),
                "high": round(h, 3),
                "low": round(l, 3),
                "close": round(c, 3),
                "volume": 120000 + i * 500,
            })
        return bars

    def test_backtest_respects_t_plus_one_star_lot_and_finite_metrics(self):
        bars = self._make_bars(130)
        res = self.bt.run_backtest(bars, "688981.SH", initial_capital=500_000.0, mod=self.client_mod)
        self.assertEqual(res["symbol"], "688981.SH")
        self.assertEqual(res["bars"], 130)
        self.assertTrue(math.isfinite(res["final_nav"]))
        self.assertTrue(math.isfinite(res["total_return_pct"]))
        self.assertLessEqual(res["max_drawdown_pct"], 0.0)
        self.assertGreaterEqual(res["total_fee"], 0.0)

        last_buy_day = ""
        for tr in res["trades"]:
            if tr["side"] == "buy":
                # STAR Market 688xxx buy must be >= 200 shares
                self.assertGreaterEqual(tr["qty"], 200)
                last_buy_day = tr["day"]
            elif tr["side"] == "sell":
                # T+1 settlement: cannot sell on the same calendar day
                self.assertGreater(tr["day"], last_buy_day)
                self.assertGreater(tr["fee"], 0.0)

        # Ensure output is strictly JSON-serializable (no NaN / Inf)
        encoded = json.dumps(res, allow_nan=False)
        self.assertIn("688981.SH", encoded)

    def test_parse_timestamp_formats(self):
        for raw, expected_day in [
            ("2026-12-06", "2026-12-06"),
            ("2026-12-06 14:30:00", "2026-12-06"),
            ("20261206", "2026-12-06"),
            ("2026/12/06", "2026-12-06"),
        ]:
            ms, day = self.bt.parse_timestamp(raw)
            self.assertGreater(ms, 0)
            self.assertEqual(day, expected_day)


if __name__ == "__main__":
    unittest.main()
