# Changelog

## [v2.0.0] - 2026-12-07 (Open-Source Public Release · Phase 3/4 + Terminal Overhaul)

### Phase 3 & 4 — Multi-Channel Alerting, Reconciliation, Read-Only MCP & Offline Backtest
- **Multi-channel tiered Webhook alerting (`AlertWebhookService` + `AlertsAndReconcileController` + `/admin/alerts`)**: Supports Feishu interactive colored cards, WeCom markdown, DingTalk markdown, Telegram Bot, and generic JSON webhooks persisted in the existing `settings` table (`alert_webhooks_json`, zero SQL migration). Features P0/P1/P2 severity routing, `(channel, dedupKey)` cooldown deduplication, masked URL tokens, SSRF validation blocking `169.254.0.0/16` / IPv6 link-local / cloud metadata hosts, and a 100-item in-memory delivery ring buffer. Wired into Kill-Switch (`P0`), Cancel-All (`P0`), compliance `critical`/`kill_switched` heartbeats (`P0`), broker `filled` orders (`P1`), client disconnect (`P1`), Kill-Switch resume (`P1`), and client reconnect (`P2`).
- **Three-way order reconciliation & slippage attribution (`OrderReconciler` + `OrdersPage` tab)**: Greedy time-window matching on `(client_id, symbol, side)` pairing strategy intent orders with broker fill reports (`GET /api/web/orders/reconcile`). Reports match rate, average adverse slippage (`bps`), total slippage cost (CNY), execution latency (`ms`), fees, `qty_mismatch` flags, missing intents, and orphan broker fills.
- **Strictly read-only MCP Server (`mcp/qmt_mcp_server.py` + `mcp/README.md`)**: Pure Python stdlib STDIO JSON-RPC 2.0 server exposing 6 `GET`-only query tools (`qmt_get_fleet_summary`, `qmt_list_clients`, `qmt_get_positions`, `qmt_get_compliance`, `qmt_get_signals`, `qmt_get_market_bars`) with zero mutating/order/kill-switch surfaces.
- **Standalone offline A-share backtest CLI (`tools/offline_backtest.py`)**: Directly imports live `SMCEngine`, `ICTEngine`, and `normalize_order_qty()` from `client/xbysmc_client.py` for research-to-live parity without a running QMT terminal; models T+1 settlement, STAR Market 200-share buy minimum, commission (min 5 CNY), 0.05% sell stamp tax, and slippage (`bps`).
- **Open-source release & operations kit**: Added Apache-2.0 `LICENSE`, flagship bilingual `README.md` / `README_EN.md`, `docs/ARCHITECTURE.md`, custom hero banner (`1600×900`) & Open-Graph social preview (`1280×640`), 10 headless-Chromium UI screenshots (100% synthetic demo fixtures), `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, GitHub issue/PR templates, and squashed clean git history removing legacy brand artifacts prior to public visibility.
- **Expanded automated tests (35 total)**: `.NET 10` xUnit `12/12` (added webhook SSRF/mask/payload + reconciler slippage tests), Python `unittest` `17/17` (added `test_tools_and_mcp.py` enforcing read-only MCP & T+1/STAR backtest invariants), frontend Vitest `6/6`.

## [2026.12.06.224] - 2026-12-06 (v2.0 Terminal UI Overhaul + SMC/ICT K-Line + SignalR)

### Phase 0 — Security & Debt Fixes
- Upgraded `MySqlConnector` from `2.6.0` to `2.6.2` (resolved `NU1902` / `GHSA-473q-m89c-ghf8`).
- Resolved all 6 pre-existing `CS8602` nullable dereference warnings in `OperatorRepository.cs` and `WebDataController.cs`.
- Eliminated 3 residual brand strings split across `<span>` tags in legacy `login.html`, `dashboard.html`, and `advisor.html` by replacing legacy pages with the unified SPA bundle; added root `DESIGN.md`.

### Phase 1 — Modern React 19 Trading Terminal (`web/` → `server/wwwroot/`)
- Replaced 4 fragmented legacy HTML files (`admin.html` 2,567 LOC / 17 overflowing top tabs) with a unified **React 19 + TypeScript + Vite + Tailwind CSS v4** SPA (`HashRouter` for root + reverse-proxy subpath safety; legacy `*.html` redirected cleanly).
- Added **5-group collapsible sidebar**, top Command Bar with **`Ctrl+K` global command palette (`pinyin-pro` A-share pinyin search)**, live Shanghai Index (`000001.SH`) market structure lamp, CSRC 2025-07-07 compliance quota pill, `Shift+E` Kill-Switch trigger, dark/light theme toggle, compact/comfortable density toggle, and yuan/wan unit toggle.
- Preserved strictly **in-memory CSRF token** storage in `web/src/lib/http.ts` (zero `localStorage`/`sessionStorage` usage) and extended `CsrfGuard` to protect `/hubs/*` SignalR negotiate requests.
- Added ASP.NET Core **SignalR Hub** (`/hubs/terminal`) with role-scoped groups (`role:admin`, `role:operator`, `role:advisor`, `account:{acct}`) and throttled topic-invalidation broadcasts (zero data-masking bypass).
- Rebuilt **mobile Day-T operator PWA** (`/operator`) with real-time SignalR refresh, accessible pinch-zoom, audio/vibration feedback, and touch/mouse **Slide-to-Confirm** order controls replacing native `confirm()`.
- Reorganized 30+ risk parameters into **5 semantic cards** with quick presets (保守防守 / 均衡标准 / 进取进攻) and a **field-level Diff confirmation modal** before single/batch saves.
- Fixed legacy dark-mode white-on-white AI log modal, A-share red/green signal inversion (`state_bull`=red, `state_bear`=green), green destructive clear buttons (now red `danger` + confirmation dialog), and stale manual order chase copy.

### Phase 2 — Interactive SMC/ICT K-Line Drawer, Signal Funnel & QuantStats Reports
- Added dual-source `MarketBarsService` + `GET /api/web/market/bars` & `/overview` (primary: on-demand `fetch_bars` command to online QMT client; configurable fallback: public Eastmoney adjusted K-lines via `EnablePublicMarketFallback`; honest `unavailable` state when both offline) with strict role/mask authorization checks.
- Added pure-function C# `SmcStructureAnalyzer` (`BOS`/`CHoCH` internal & swing lines, `OB` supply/demand zones with breaker tracking, 3-bar `FVG` active/mitigated zones, `ATR(14)` trailing stop).
- Added `fetch_bars` handler & `build_bars_payload()` in `client/xbysmc_client.py` (`VERSION 2026.12.06.224`, 100% pure ASCII, zero extra imports) exporting live `OHLCV` + `ICTEngine` `IctOB`/`IctFVG` boxes to `POST /api/v1/client/bars`.
- Built global slide-over / fullscreen **`KLineChart`** SMC/ICT drawer (`SymbolChartDrawer`) with custom overlays (`smcZoneBox`, `smcStructLine`, `smcPlanLine`, `smcTradePin`, `smcAtrLine`), timeframe selector (`分时`/`1m`/`15m`/`60m`/`日K`), layer toggles, and **D1 + intraday split dual-pane mode**.
- Upgraded **Signals** view with ECharts buy-gate interception funnel, semantic `ReasonChip` badges, dual `拟真 vs 纯信号` cumulative return curves, and `@tanstack/react-virtual` row virtualization.
- Upgraded **Positions** with ECharts Treemap heatmap & sector exposure ring; upgraded **Reports** with synchronized Equity + Underwater Drawdown dual chart, CAGR/Sortino/Calmar/volatility/profit-factor KPIs, and shaded P&L heatmap calendar.
- Expanded C# xUnit (`10` tests), Python `unittest` (`12` tests), added frontend **Vitest** (`6` tests), and updated `.github/workflows/ci.yml` with a dedicated `web-frontend` job.

## [2026.12.06.223] - 2026-12-06 (P0 + P1 Hardening Release)

### Security & Desensitization (P0)
- Removed all hardcoded credentials, API keys, broker fund account IDs, branch locations, personal holdings notes, and private domain/local-path literals; added `server/appsettings.example.json` and `.gitignore`.
- Disabled `DeepSeekService` local CLI subprocess runner by default (`EnableCliRunner=false`), blocked modifying `deepseek_cli_command` via HTTP, and added `SafeJoinInDir` path-traversal guard.
- Restricted `ForwardedHeaders` to configurable `TrustedProxies` (default loopback only) and required per-process random `NotifyToken` on `POST /api/web/deepseek/job/notify`.
- Enforced `SameSite=Strict` + configurable `SecurePolicy` cookies and added strictly **in-memory** CSRF token verification (`CsrfGuard` + `wwwroot/js/security.js`, zero `localStorage` usage).
- Fixed `HmacAuthFilter` to verify HMAC signatures (including `QueryString`) **before** registering nonces in a bounded `NonceCache` (`100,000` cap) and enforced `MaxClientBodyBytes` (`4 MiB`).
- Replaced unbounded case-sensitive login lockout dict with bounded `LoginThrottle` (normalized `(ip, username)`, resets count after expiry) and added ASP.NET Core per-IP rate limiting (`429`).
- Extended `DataMasker` (`mask_holdings`) to cover all customer-readable endpoints (`plans`, `scan`, `signals`, `dayt`, `report/symbols`, `report/positions`, `orders/search`).
- Hardened `admin.html` tables with `escHtml()`, removed unsafe inline `JSON.stringify` in `onclick`, and locked `#dsCliCmd` read-only.
- Added random 128-bit `access_key` generation on first boot and fail-closed startup guard when no admin exists and `DefaultAdminPassword` is `< 8` chars.

### Stability & Housekeeping (P0)
- Fixed `BackupService` stdout/stderr sequential pipe deadlock via concurrent `Task.WhenAll` and switched export temp paths to `Guid` unique names with audit logging.
- Completed `ClientRepository.DeleteCascadeAsync` to clean up `backtest_signals`, `backtest_runs`, `plans`, `strategy_rounds`, `connection_events`, `operator_accounts`, `operator_dayt`, and `advisor_clients`.
- Removed 59 unused vendor files (`9.33 MiB` of unreferenced Bootstrap/jQuery sources & `.map` files) while keeping `echarts.min.js`; dropped stale orphan `client/xbysmc_model.py`.
- Fixed `Comm.flush()` blocking freeze on server disconnect (break immediately on first failure + `15s→120s` exponential backoff + `5` items / `1.5s` cap per tick).
- Fixed `Comm.register()` using global `TRADING_PWD` instead of instance `self.trading_pwd`; capped raw socket HTTP responses at `8 MiB`.
- Fixed A-share board lot normalization (`normalize_order_qty`): STAR Market `688/689` min `200` shares buy (step `1`), full-close sells preserve `<100` odd lots.

### Risk Control & CSRC 2025-07-07 Compliance (P1)
- Added client `ComplianceGuard` tracking sliding 1-second order+cancel rate (`<300/s`), daily total (`<20,000/day`), cancel ratio (`60%/80%`), single-order notional cap, duplicate signal cooldown, and local kill-switch state.
- Refactored order chase from fixed `0.10` RMB / `1.0s × 40` to adaptive `0.2%` step (`compute_chase_step`, clamped to `±2%` price cage & board limits) with stepped backoff (`3.0s+`, max `6` tries).
- Added negative/False return-code checking on live `passorder` calls.
- Added server `RiskComplianceTracker` (fleet-wide same-beneficial-owner aggregate + per-client telemetry via heartbeat/orders) and password-confirmed `Kill-Switch` / `Cancel-All` / `Resume` APIs & console UI bar.
- Added xUnit C# tests (`tests/QmtSmc.Tests`), Python client logic tests (`tests/client/test_client_logic.py`), and GitHub Actions CI (`.github/workflows/ci.yml`).
