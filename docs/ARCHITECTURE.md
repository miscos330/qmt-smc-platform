# System Architecture — QMT-SMC Platform v2.0

This document details the runtime topology, authentication & isolation boundaries, real-time push fabric, dual-source market bar pipeline, CSRC `2025-07-07` compliance controls, alerting pipeline, and offline research-to-live parity model.

---

## 1. High-Level Topology

```mermaid
flowchart TB
  subgraph Brokers["QMT / MiniQMT Broker Terminals (Windows)"]
    Q1["xbysmc_client.py #1<br/>SMC/ICT Engine + Adaptive Chase<br/>Local Rate Guardrails (#coding:gbk)"]
    Q2["xbysmc_client.py #N<br/>Follow-Mode or Independent Scan"]
  end

  subgraph Server["QmtSmcServer (.NET 10 WPF + ASP.NET Core 10)"]
    HMAC["HmacAuthFilter<br/>PBKDF2/HMAC-SHA256 + NonceCache"]
    API_C["ClientApiController<br/>/api/v1/client/*"]
    API_W["WebData / Market / Alerts<br/>/api/web/* (Cookie + In-Mem CSRF)"]
    HUB["TerminalHub (/hubs/terminal)<br/>Role-Scoped SignalR Groups"]
    COMP["RiskComplianceTracker<br/>Per-Account + Fleet Penetration"]
    BARS["MarketBarsService<br/>Primary QMT fetch_bars + Fallback"]
    ALERT["AlertWebhookService<br/>Cooldown Dedup + SSRF Guard"]
    RECON["OrderReconciler<br/>Greedy Time-Window Matcher"]
    MASK["DataMasker<br/>Recursive Symbol/Name Masking"]
    DB[(MySQL 8<br/>Monthly Partitioned Tables)]
  end

  subgraph Clients["Control Interfaces"]
    SPA["React 19 + TS SPA (server/wwwroot)<br/>Admin / Customer / Advisor / Day-T PWA"]
    MCP["mcp/qmt_mcp_server.py<br/>STDIO JSON-RPC 2.0 (Read-Only)"]
    HOOKS["Feishu / WeCom / DingTalk / Telegram"]
  end

  subgraph Research["Offline Research Parity"]
    BT["tools/offline_backtest.py<br/>Imports SMCEngine & ICTEngine directly"]
  end

  Q1 <-->|"HMAC-SHA256 + Nonce + 60s Window"| HMAC
  Q2 <-->|"HMAC-SHA256 + Nonce + 60s Window"| HMAC
  HMAC --> API_C
  API_C --> COMP
  API_C --> HUB
  API_C --> ALERT
  API_C --> BARS
  API_C <--> DB
  API_W <--> DB
  API_W --> COMP
  API_W --> BARS
  API_W --> RECON
  API_W --> ALERT
  API_W --> MASK
  SPA <-->|"HTTPS Cookie + X-CSRF-Token"| API_W
  SPA <-->|"WebSocket / SSE / LP"| HUB
  MCP -->|"GET-only Cookie Session"| API_W
  ALERT -->|"P0 / P1 / P2 Cards"| HOOKS
  BT -.->|"Same Python classes"| Q1
```

---

## 2. Security & Multi-Role Isolation

| Boundary | Mechanism | Key Files |
| --- | --- | --- |
| **Client → Server (`/api/v1/client/*`)** | Per-client key derived via `HmacAuthenticator.DeriveKey(accessKey, account)`. Signs `METHOD + PATH+QUERY + TIMESTAMP_MS + NONCE + SHA256(BODY)` using constant-time comparison. Bounded `NonceCache` prevents replay attacks and OOM exhaustion. | `server/Security/HmacAuthenticator.cs`, `server/Security/NonceCache.cs`, `server/Filters/HmacAuthFilter.cs` |
| **Web → Server (`/api/web/*`, `/hubs/*`)** | `HttpOnly` signed auth cookie (`SameSite=Strict`). All mutating requests (`POST`/`PUT`/`DELETE`/`PATCH`) **including `/hubs/terminal/negotiate`** require `X-CSRF-Token` validated via `CsrfGuard.Validate` (constant-time). The SPA stores the token **strictly in JS module memory** (`web/src/lib/http.ts`), never in Web Storage. | `server/Security/CsrfGuard.cs`, `web/src/lib/http.ts` |
| **Brute-Force Protection** | Case-insensitive normalized `(IP, username)` lockout in `LoginThrottle` with bounded map size and automatic reset after lock expiration. | `server/Security/LoginThrottle.cs` |
| **Data Masking (`mask_holdings` / `advisor`)** | Recursive `DataMasker` redacts `600519.SH → 6****9` and `贵州茅台 → 贵***`. Masked users receive `403 Forbidden` on `GET /api/web/market/bars` to prevent unmasked side-channel inference via chart queries. | `server/Security/DataMasker.cs`, `server/Controllers/MarketController.cs` |
| **Dangerous Risk Actions** | Kill-Switch (`/api/web/risk/kill-switch`), Cancel-All (`/api/web/risk/cancel-all`), and Resume (`/api/web/risk/resume`) require `AdminOnly` policy **plus secondary password verification** and emit audit log rows + SignalR broadcasts + P0/P1 webhooks. | `server/Controllers/WebDataController.cs` |
| **Outbound Webhook SSRF Guard** | `AlertWebhookService.IsSafeWebhookUrl` restricts schemes to `http`/`https`, blocks `169.254.0.0/16`, IPv6 link-local (`fe80::/10`), and cloud metadata hostnames (`169.254.169.254`, `metadata.google.internal`). Stored webhook URLs are masked before leaving the API. | `server/Services/AlertWebhookService.cs` |
| **DeepSeek AI Runner** | Zero hardcoded API key (`DefaultKey = ""`). Local CLI execution is disabled by default (`EnableCliRunner = false`). Notification callback validates per-process random token; file reads pass `SafeJoinInDir` traversal guard. | `server/Services/DeepSeekService.cs` |
| **Read-Only MCP Server** | Pure Python stdlib STDIO server exposes exactly 6 `GET`-only query tools. Order placement, cancellation, config save, and kill-switch methods do not exist and are rejected by unit tests. | `mcp/qmt_mcp_server.py`, `tests/client/test_tools_and_mcp.py` |

---

## 3. SignalR Real-Time Fabric (`/hubs/terminal`)

`TerminalHub` assigns authenticated connections to least-privilege groups on connect:

- `role:admin` — receives heartbeats, signals, connections, compliance alerts, plans, positions, account, and order refreshes.
- `account:<account>` — customer accounts receive refreshes strictly scoped to their own bound account (zero cross-account leakage).
- `role:advisor` / `role:operator` — scoped operational updates without exposing cross-customer raw positions.

`TerminalBroadcaster` applies per-topic throttling (e.g., `1000 ms` for heartbeats, `500 ms` for signals, `800 ms` for positions/account) to prevent UI render storms during volatile market opens.

---

## 4. Dual-Source K-Line & SMC/ICT Overlay Pipeline

When the operator clicks any ticker (`SymbolLink`) or searches via `Ctrl+K`:

1. Frontend requests `GET /api/web/market/bars?symbol=600519.SH&period=60m&limit=180` (plus `period=1d` in parallel when **D1 双屏** is active).
2. **Primary source (`qmt_live`)**: `MarketBarsService` enqueues an on-demand `fetch_bars` command to an online QMT client. `xbysmc_client.py` calls `build_bars_payload()` using its live `SMCEngine` / `ICTEngine` state and posts the payload back to `POST /api/v1/client/bars`.
3. **Optional fallback (`public_eastmoney`)**: If no QMT client responds within the timeout and `ServerOptions.EnablePublicMarketFallback` is enabled, `MarketBarsService` fetches OHLCV bars from Eastmoney and runs `SmcStructureAnalyzer.Analyze()` server-side in C# to compute `OB`, `FVG`, `BOS`/`CHoCH`, and `ATR` trailing stops.
4. Response merges database trade markers (`orders`), `signals`, pending `plans`, and optional `backtest_signals` into one `MarketBarsResponse`, rendered by five custom `KLineChart` overlays in `SymbolChartDrawer.tsx`.

---

## 5. CSRC `2025-07-07` Algorithmic Trading Compliance

Under the Shanghai / Shenzhen / Beijing Stock Exchange implementation rules effective `2025-07-07` (high-frequency identification threshold: `>= 300` orders+cancels/sec **or** `>= 20,000` orders+cancels/day):

- **Client-side local guard (`xbysmc_client.py`)**: Enforces per-second token limit, daily hard cap, duplicate-order cooldown, single-order notional limit, and adaptive chase cancel-ratio guard (`_cancel_ratio_guard`) *before* calling QMT order APIs.
- **Server-side penetration aggregation (`RiskComplianceTracker.cs`)**: Aggregates per-second peaks and daily order+cancel totals across **all linked accounts** (same beneficial owner penetration), flagging `ok → warn → critical` in the global header pill and triggering P0 webhook alerts.

---

## 6. Three-Way Order Reconciliation & Slippage Attribution

`OrderReconciler.Reconcile()` matches **strategy intent orders** against **broker fill reports** using greedy nearest-time matching on `(client_id, symbol, side)` within a configurable window (`±1` to `±240` min, default `±10` min), excluding canceled/rejected rows:

- **Adverse slippage (bps)**: `buy: (fill - intent) / intent * 10000`, `sell: (intent - fill) / intent * 10000` (positive = worse than intended price).
- **Outputs**: Match rate, average slippage (bps), total slippage cost (CNY), total broker fee, execution latency (`fillTime - intentTime`), `qty_mismatch` rows, missing intents (dropped signals), and orphan broker fills (manual or out-of-window trades).

---

## 7. Multi-Channel Alerting Matrix

| Level | Trigger Events | Default Dedup Key |
| --- | --- | --- |
| **P0** | Admin Kill-Switch, Cancel-All, client compliance `kill_switched` or `critical` | `ks:<scope>`, `cancelall:<scope>`, `comp:<clientId>:<kind>` |
| **P1** | Broker `filled` order report, client heartbeat timeout (`disconnect`), Kill-Switch resumed | `fill:<clientId>:<orderId>`, `conn:<clientId>:disconnect`, `resume:<scope>` |
| **P2** | Client heartbeat resumed (`connect`), manual test ping | `conn:<clientId>:connect` |

Channels persist as JSON inside the existing `settings` table (`key = alert_webhooks_json`), requiring zero schema migration. Supported payload formatters: `feishu` (interactive colored card), `wecom` (markdown), `dingtalk` (markdown), `telegram` (`sendMessage`), and `generic` JSON.

---

## 8. Research-to-Live Parity (`tools/offline_backtest.py`)

Rather than re-implementing strategy indicators in a separate backtest framework (which introduces drift), `tools/offline_backtest.py` dynamically imports `SMCEngine`, `ICTEngine`, and `normalize_order_qty()` straight from `client/xbysmc_client.py` and replays CSV OHLCV bars under A-share rules:

- **T+1 settlement**: Positions bought on day $D$ cannot be closed until day $> D$.
- **Board lot normalization**: STAR Market (`688xxx`/`689xxx`) minimum 200-share buy increment; Main/ChiNext 100-share lot; odd-lot full close supported.
- **Transaction costs**: Configurable commission (default `0.025%`, min `5` CNY), sell-side stamp tax (`0.05%`), and two-way slippage (`bps`).
