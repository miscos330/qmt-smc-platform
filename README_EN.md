<div align="center">

<img src="docs/assets/hero-banner.png" alt="QMT-SMC Platform v2.0 Banner" width="100%" />

<br />
<br />

# QMT-SMC Platform `v2.0`

**Multi-Account Quantitative Trading & Risk Control Terminal for China A-Share QMT / MiniQMT**  
*Smart Money Concepts (SMC) & ICT · Interactive KLineChart Overlays · Real-Time SignalR · CSRC `2025-07-07` Compliance Guardrails · Multi-Channel Alerts · Read-Only MCP*

<p>
  <a href="https://github.com/miscos330/qmt-smc-platform/actions/workflows/ci.yml">
    <img src="https://github.com/miscos330/qmt-smc-platform/actions/workflows/ci.yml/badge.svg" alt="CI Status" />
  </a>
  <a href="https://github.com/miscos330/qmt-smc-platform/releases/tag/v2.0.0">
    <img src="https://img.shields.io/badge/release-v2.0.0-d4af37?style=flat" alt="Release v2.0.0" />
  </a>
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/license-Apache--2.0-blue?style=flat" alt="Apache-2.0 License" />
  </a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat&logo=dotnet&logoColor=white" alt=".NET 10" />
  <img src="https://img.shields.io/badge/React-19-61DAFB?style=flat&logo=react&logoColor=black" alt="React 19" />
  <img src="https://img.shields.io/badge/Python-QMT%20%23coding%3Agbk-3776AB?style=flat&logo=python&logoColor=white" alt="Python QMT" />
  <img src="https://img.shields.io/badge/CSRC-2025--07--07%20Compliant-ef4444?style=flat" alt="CSRC 2025-07-07" />
</p>

[简体中文](README.md) · **English** · [Architecture & Security](docs/ARCHITECTURE.md) · [Changelog](CHANGELOG.md) · [Read-Only MCP](mcp/README.md) · [Contributing](CONTRIBUTING.md)

</div>

---

## Why QMT-SMC Platform?

Broker-embedded QMT / MiniQMT editors work for running a single standalone script, but scaling to **multiple live A-share accounts, intraday discretionary overrides, Day-T operator workflows, and cross-account regulatory rate monitoring** quickly breaks down without centralized observability and controls.

**QMT-SMC Platform v2.0** unifies a pure-ASCII in-QMT Python execution engine, a `.NET 10` WPF + ASP.NET Core control server, an institutional dark/light **React 19** terminal SPA, a strictly **read-only MCP server**, and a **research-to-live parity offline backtest CLI**.

| Capability | Raw QMT Scripts | Basic Web Panels | **QMT-SMC Platform v2.0** |
| :--- | :---: | :---: | :---: |
| Multi-account supervision & remote toggle | ✗ Manual RDP | △ HTTP polling | **✓ Role-scoped SignalR real-time hub + batch dispatch** |
| SMC / ICT chart structure visualization | ✗ Plain text logs | ✗ Line charts only | **✓ `KLineChart` OB / FVG / BOS / CHoCH / ATR + D1 split dual-pane** |
| CSRC `2025-07-07` algo-trading compliance | ✗ Unprotected | △ Per-account only | **✓ Client rate limiter + fleet-wide penetration aggregation + Kill-Switch** |
| Signal gate explainability | ✗ Opaque skips | ✗ Raw table | **✓ 8-reason interception funnel + simulated vs. raw curve + virtualization** |
| Order reconciliation & slippage attribution | ✗ Manual spreadsheets | ✗ None | **✓ Greedy intent-vs-fill matcher, adverse slippage (bps/CNY), missing & orphan lists** |
| Multi-channel tiered alerting | ✗ Screen-watching | △ Single hook | **✓ Feishu Cards / WeCom / DingTalk / Telegram / JSON + cooldown dedup + SSRF guard** |
| Mobile Day-T execution collaboration | ✗ None | △ Accidental taps | **✓ Mobile PWA with Slide-to-Confirm cards + audio/haptic cues** |
| Safe AI assistant integration | ✗ None | ✗ Risky write APIs | **✓ Pure-stdlib STDIO read-only MCP (6 GET tools, unit-tested zero mutation)** |
| Research-to-live strategy parity | △ Indicator drift | ✗ Divergent code | **✓ `tools/offline_backtest.py` imports live `SMCEngine` & `ICTEngine` directly** |

---

## Visual Showcase

> **Synthetic Data Notice**: Every screenshot below was captured in headless Chromium directly from the real production build (`server/wwwroot/`). All accounts (`Demo-Alpha`, etc.), balances, positions, orders, and PnL numbers are **100% synthetic demo fixtures** — not real client accounts or performance guarantees.

### Command Center & Interactive SMC/ICT Dual-Pane Drawer

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screen-dashboard.png" alt="Command Center Dark Theme" />
      <p align="center"><sub><b>Command Center</b> — 5-group collapsible sidebar, <code>Ctrl+K</code> pinyin palette, Shanghai Index gate lamp, CSRC compliance pill, <code>Shift+E</code> Kill-Switch</sub></p>
    </td>
    <td width="50%">
      <img src="docs/assets/screen-kline-smc.png" alt="Interactive KLineChart SMC/ICT Drawer" />
      <p align="center"><sub><b>KLineChart D1 + 60m Split Drawer</b> — <code>OB</code> / <code>FVG</code> zones, <code>BOS</code> / <code>CHoCH</code> lines, <code>ATR(14)</code> trailing stop, trade pins &amp; plan lines</sub></p>
    </td>
  </tr>
</table>

### Signal Interception Funnel & Positions Treemap

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screen-signals-funnel.png" alt="Signal Interception Funnel" />
      <p align="center"><sub><b>Signal Interception Funnel</b> — ECharts buy-gate funnel, color-coded reason chips, simulated vs. pure-signal return curves</sub></p>
    </td>
    <td width="50%">
      <img src="docs/assets/screen-positions-treemap.png" alt="Positions Treemap and FVG Plans" />
      <p align="center"><sub><b>Positions &amp; FVG Plans Desk</b> — Market-cap/PnL Treemap heatmap, sector exposure ring, manual order desk &amp; mirrored plan queue</sub></p>
    </td>
  </tr>
</table>

### QuantStats Analytics & Three-Way Reconciliation

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screen-report-quantstats.png" alt="QuantStats Analytics Report" />
      <p align="center"><sub><b>QuantStats Report</b> — Synchronized equity &amp; underwater drawdown charts, CAGR / Sharpe / Sortino / Calmar KPIs &amp; PnL heatmap calendar</sub></p>
    </td>
    <td width="50%">
      <img src="docs/assets/screen-reconcile.png" alt="Three-Way Reconciliation & Slippage Attribution" />
      <p align="center"><sub><b>Three-Way Reconciliation</b> — Strategy intent vs. broker fill matching, latency (ms), adverse slippage (bps &amp; CNY), missing &amp; orphan lists</sub></p>
    </td>
  </tr>
</table>

### Multi-Channel Webhook Alerts & 5-Card Risk Configuration

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screen-alerts.png" alt="Multi-Channel Webhook Alerts" />
      <p align="center"><sub><b>Tiered Webhook Alerting</b> — Feishu / WeCom / DingTalk / Telegram / JSON, P0/P1/P2 filtering, masked tokens, cooldown dedup &amp; delivery ring buffer</sub></p>
    </td>
    <td width="50%">
      <img src="docs/assets/screen-risk-config.png" alt="Risk Configuration" />
      <p align="center"><sub><b>5-Card Risk Configuration</b> — 30+ parameters grouped semantically, risk presets &amp; field-level Diff modal prior to saving</sub></p>
    </td>
  </tr>
</table>

### Light Theme & Mobile Day-T Operator PWA

<table>
  <tr>
    <td width="72%">
      <img src="docs/assets/screen-light-mode.png" alt="Light Theme Command Center" />
      <p align="center"><sub><b>Light Theme</b> — Low-glare daylight palette using standard China A-share semantics (red up / green down)</sub></p>
    </td>
    <td width="28%">
      <img src="docs/assets/screen-operator-pwa.png" alt="Mobile Day-T Operator PWA" />
      <p align="center"><sub><b>Mobile Day-T PWA</b> — Touch/mouse Slide-to-Confirm controls &amp; haptic/audio feedback</sub></p>
    </td>
  </tr>
</table>

---

## Architecture Overview

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the complete Mermaid topology, HMAC-SHA256 + `NonceCache` protocol, in-memory CSRF guard, SignalR group isolation, dual-source K-line pipeline (`qmt_live` → optional `public_eastmoney` fallback), and SQL partitioning scheme.

---

## Quick Start

### Prerequisites

- **Server**: Windows 10/11 (x64), [.NET 10 SDK](https://dotnet.microsoft.com/), MySQL 8.0+
- **Frontend dev (optional — pre-built `server/wwwroot/` is included)**: Node.js 22+, `pnpm` 12
- **Strategy client**: Broker QMT / MiniQMT (Windows built-in Python 3)
- **MCP / Offline backtest CLI**: Python 3.10+ on any OS (stdlib only)

### 1. Server Setup

```powershell
git clone https://github.com/miscos330/qmt-smc-platform.git
cd qmt-smc-platform

Copy-Item server\appsettings.example.json server\appsettings.json
```

Fill in your MySQL 8 connection string and an initial `DefaultAdminPassword` (minimum **8 characters**; server fails closed on first boot if unset and no admin exists). Leave `DefaultAccessKey` empty to auto-generate a 128-bit random client access key.

```powershell
dotnet build QmtSmc.sln -c Release
dotnet run --project server\XbyFund.csproj -c Release
```

Open `http://127.0.0.1:8899`. For public exposure, terminate TLS behind Nginx/Caddy and set `TrustedProxies` + `CookieSecurePolicy`.

### 2. Frontend Build (Optional)

```bash
cd web
pnpm install --frozen-lockfile
pnpm build   # typecheck + output to ../server/wwwroot/
pnpm test    # Vitest unit tests
```

### 3. QMT Strategy Client

1. Copy the generated `access_key` from **Admin → Backup & Access Key**.
2. Load [client/xbysmc_client.py](client/xbysmc_client.py) (`#coding:gbk`, 100% pure ASCII, zero external imports) into your broker QMT editor.
3. Configure server URL, account, and access key locally; validate heartbeats, `fetch_bars`, and signals on a **paper/simulated account** first.

### 4. Read-Only MCP Server (Optional)

Full instructions in [mcp/README.md](mcp/README.md). Exposes 6 strictly `GET`-only tools (`qmt_get_fleet_summary`, `qmt_list_clients`, `qmt_get_positions`, `qmt_get_compliance`, `qmt_get_signals`, `qmt_get_market_bars`).

### 5. Offline A-Share SMC/ICT Backtest CLI (No QMT Required)

```bash
python tools/offline_backtest.py \
  --csv path/to/600519_60m.csv \
  --symbol 600519.SH \
  --capital 500000 \
  --slippage-bps 5 \
  --atr-mult 2.0 \
  --json-out result.json
```

Models A-share **T+1 settlement**, **STAR Market (`688/689`) 200-share minimum lot**, commission (`0.025%`, min `5` CNY), sell stamp tax (`0.05%`), and two-way slippage (`bps`).

---

## Automated CI & Security Checks

Every commit runs 4 jobs in [.github/workflows/ci.yml](.github/workflows/ci.yml):

1. **React 19 / TS Build & Vitest** (`tsc --noEmit`, `vite build`, `vitest run` — 6 tests)
2. **.NET 10 Build & Unit Tests** (`dotnet test QmtSmc.sln -c Release` — 12 xUnit tests covering HMAC, Nonce, CSRF, rate-limit/throttle, recursive masking, compliance penetration, SMC structure analyzer, webhook SSRF guard & payloads, order reconciler slippage)
3. **Python QMT Client / MCP / Backtest Tests** (`py_compile` + `unittest` — 17 tests verifying board lots, pure ASCII, backoff, compliance guard, strictly read-only MCP toolset, and T+1 offline backtest)
4. **Gitleaks `v8.30.1` Secret Scan** (full git history + working tree)

---

## Disclaimer

> [!WARNING]
> This software is provided solely for **quantitative systems engineering, research, and educational purposes**. It does not constitute financial advice, investment recommendations, or regulatory counsel. Algorithmic trading carries substantial risk of capital loss. Always verify strategy rules, compliance thresholds, and broker API behavior on simulated accounts before deploying live capital. Licensed under [Apache-2.0](LICENSE) strictly on an "AS IS" basis without warranty or liability.

---

## License & Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) and [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md). Licensed under **[Apache License 2.0](LICENSE)**.
