#!/usr/bin/env python3
"""
QMT-SMC Read-Only MCP Server (STDIO JSON-RPC 2.0, pure Python stdlib).

Allows AI coding/research assistants (Claude Desktop, Cursor, Antigravity, Codex)
to inspect live portfolio state, CSRC 2025-07-07 compliance quotas, SMC/ICT signals,
and interactive K-line structures WITHOUT ever exposing order-placement or kill-switch
mutation endpoints.

Environment variables:
  QMT_SERVER_URL   Base URL of QmtSmcServer (default: http://127.0.0.1:8899)
  QMT_USERNAME     Web account username (admin/customer/advisor; read-only queries)
  QMT_PASSWORD     Web account password (read from env only; never logged)
"""

import http.cookiejar
import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request

PROTOCOL_VERSION = "2024-11-05"
SERVER_INFO = {"name": "qmt-smc-readonly", "version": "2.0.0"}

TOOLS = [
    {
        "name": "qmt_get_fleet_summary",
        "description": "Get global portfolio summary (total asset, daily PnL, cumulative PnL, online/total clients). Read-only.",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "qmt_list_clients",
        "description": "List connected/offline QMT clients with version, latency, authorization, running flag, and asset metrics. Read-only.",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "qmt_get_positions",
        "description": "Get current positions and account summary (respects server DataMasker rules). Read-only.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "client_id": {"type": "string", "description": "Optional client_id filter (empty = all)"}
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "qmt_get_compliance",
        "description": "Get real-time CSRC 2025-07-07 algorithmic trading compliance telemetry (daily order+cancel count, peak/sec, cancel ratio, kill-switch flag). Admin only, read-only.",
        "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    {
        "name": "qmt_get_signals",
        "description": "Fetch recent SMC/ICT strategy signals and Shanghai Index market gate status. Read-only.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "symbol": {"type": "string", "description": "Optional A-share symbol e.g. 600519.SH"},
                "client_id": {"type": "string", "description": "Optional client_id"},
                "limit": {"type": "integer", "minimum": 1, "maximum": 200, "default": 40},
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "qmt_get_market_bars",
        "description": "Fetch OHLCV bars summary plus active SMC/ICT overlays (BOS/CHoCH, Order Blocks, Fair Value Gaps, ATR stop). Read-only.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "symbol": {"type": "string", "description": "A-share symbol e.g. 600519.SH or 000001.SH"},
                "period": {"type": "string", "enum": ["1d", "60m", "15m", "1m", "timeline"], "default": "60m"},
                "limit": {"type": "integer", "minimum": 30, "maximum": 300, "default": 120},
            },
            "required": ["symbol"],
            "additionalProperties": False,
        },
    },
    {
        "name": "qmt_get_pick_outcomes",
        "description": "Get post-selection T+5/T+10/T+20 track-record outcomes and AI-vs-rule cohort attribution (next_open excluding limit-up). Admin only, read-only.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "limit": {"type": "integer", "minimum": 1, "maximum": 500, "default": 100},
            },
            "additionalProperties": False,
        },
    },
    {
        "name": "qmt_get_market_sentiment",
        "description": "Get A-share short-term market sentiment snapshots (limit-up/down counts, broken-board rate, max consecutive boards, yesterday limit-up premium, regime). Admin only, read-only.",
        "inputSchema": {
            "type": "object",
            "properties": {
                "days": {"type": "integer", "minimum": 1, "maximum": 180, "default": 30},
            },
            "additionalProperties": False,
        },
    },
]


class QmtReadOnlyClient:
    def __init__(self, base_url: str, username: str, password: str, timeout: float = 10.0):
        self.base_url = base_url.rstrip("/")
        self.username = username
        self.password = password
        self.timeout = timeout
        self.jar = http.cookiejar.CookieJar()
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.jar))
        self.logged_in = False

    def _login(self) -> None:
        if not self.username or not self.password:
            raise RuntimeError("Set QMT_USERNAME and QMT_PASSWORD environment variables.")
        body = json.dumps({"username": self.username, "password": self.password}).encode("utf-8")
        req = urllib.request.Request(
            f"{self.base_url}/api/auth/login",
            data=body,
            headers={"Content-Type": "application/json", "Accept": "application/json"},
            method="POST",
        )
        with self.opener.open(req, timeout=self.timeout) as resp:
            data = json.loads(resp.read(1024 * 1024).decode("utf-8"))
            if not data.get("ok"):
                raise RuntimeError(data.get("msg") or "Login rejected")
        self.logged_in = True

    def get_json(self, path: str, params: dict | None = None):
        if not self.logged_in:
            self._login()
        qs = f"?{urllib.parse.urlencode({k: v for k, v in (params or {}).items() if v not in (None, '')})}" if params else ""
        if qs == "?":
            qs = ""
        url = f"{self.base_url}/{path.lstrip('/')}{qs}"
        for attempt in range(2):
            req = urllib.request.Request(url, headers={"Accept": "application/json"}, method="GET")
            try:
                with self.opener.open(req, timeout=self.timeout) as resp:
                    return json.loads(resp.read(4 * 1024 * 1024).decode("utf-8"))
            except urllib.error.HTTPError as exc:
                if exc.code == 401 and attempt == 0:
                    self.logged_in = False
                    self._login()
                    continue
                raise RuntimeError(f"HTTP {exc.code}: {exc.reason}") from exc


def dispatch_tool(client: QmtReadOnlyClient, name: str, args: dict):
    if name == "qmt_get_fleet_summary":
        return client.get_json("api/web/summary")
    if name == "qmt_list_clients":
        return client.get_json("api/web/clients")
    if name == "qmt_get_positions":
        return client.get_json("api/web/report/positions", {"clientId": args.get("client_id")})
    if name == "qmt_get_compliance":
        return client.get_json("api/web/risk/compliance")
    if name == "qmt_get_signals":
        limit = max(1, min(200, int(args.get("limit", 40))))
        overview = client.get_json("api/web/market/overview")
        signals = client.get_json(
            "api/web/signals",
            {"symbol": args.get("symbol"), "clientId": args.get("client_id"), "limit": limit},
        )
        return {"market_overview": overview, "count": len(signals), "signals": signals}
    if name == "qmt_get_market_bars":
        symbol = str(args.get("symbol") or "").strip()
        if not symbol:
            raise ValueError("symbol is required")
        period = str(args.get("period") or "60m")
        limit = max(30, min(300, int(args.get("limit", 120))))
        raw = client.get_json("api/web/market/bars", {"symbol": symbol, "period": period, "limit": limit})
        bars = raw.get("bars") or []
        return {
            "symbol": raw.get("symbol"),
            "name": raw.get("name"),
            "period": raw.get("period"),
            "source": raw.get("source"),
            "msg": raw.get("msg"),
            "bar_count": len(bars),
            "latest_bars": bars[-10:],
            "active_obs": [o for o in (raw.get("obs") or []) if o.get("active")],
            "active_fvgs": [f for f in (raw.get("fvgs") or []) if f.get("active")],
            "liquidity_pools": (raw.get("liquidity_pools") or [])[-10:],
            "recent_structures": (raw.get("structures") or [])[-10:],
            "latest_atr": (raw.get("atr") or [])[-1] if raw.get("atr") else None,
        }
    if name == "qmt_get_pick_outcomes":
        limit = max(1, min(500, int(args.get("limit", 100))))
        return client.get_json("api/web/picks/outcomes", {"limit": limit})
    if name == "qmt_get_market_sentiment":
        days = max(1, min(180, int(args.get("days", 30))))
        return client.get_json("api/web/market/sentiment", {"days": days})
    raise KeyError(f"Unknown or forbidden tool: {name}")


def handle_rpc(msg: dict, client: QmtReadOnlyClient) -> dict | None:
    req_id = msg.get("id")
    method = msg.get("method")
    params = msg.get("params") or {}

    if method == "initialize":
        return {
            "jsonrpc": "2.0",
            "id": req_id,
            "result": {
                "protocolVersion": PROTOCOL_VERSION,
                "capabilities": {"tools": {}},
                "serverInfo": SERVER_INFO,
            },
        }
    if method == "notifications/initialized":
        return None
    if method == "ping":
        return {"jsonrpc": "2.0", "id": req_id, "result": {}}
    if method == "tools/list":
        return {"jsonrpc": "2.0", "id": req_id, "result": {"tools": TOOLS}}
    if method == "tools/call":
        tname = str(params.get("name") or "")
        targs = params.get("arguments") or {}
        try:
            payload = dispatch_tool(client, tname, targs)
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {
                    "content": [{"type": "text", "text": json.dumps(payload, ensure_ascii=False, indent=2)}],
                    "isError": False,
                },
            }
        except Exception as exc:
            return {
                "jsonrpc": "2.0",
                "id": req_id,
                "result": {
                    "content": [{"type": "text", "text": f"Error: {exc}"}],
                    "isError": True,
                },
            }
    if req_id is None:
        return None
    return {"jsonrpc": "2.0", "id": req_id, "error": {"code": -32601, "message": f"Method not found: {method}"}}


def main() -> int:
    client = QmtReadOnlyClient(
        base_url=os.environ.get("QMT_SERVER_URL", "http://127.0.0.1:8899"),
        username=os.environ.get("QMT_USERNAME", ""),
        password=os.environ.get("QMT_PASSWORD", ""),
    )
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except json.JSONDecodeError as exc:
            resp = {"jsonrpc": "2.0", "id": None, "error": {"code": -32700, "message": str(exc)}}
            sys.stdout.write(json.dumps(resp) + "\n")
            sys.stdout.flush()
            continue
        out = handle_rpc(msg, client)
        if out is not None:
            sys.stdout.write(json.dumps(out, ensure_ascii=False) + "\n")
            sys.stdout.flush()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
