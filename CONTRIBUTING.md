# Contributing to QMT-SMC Platform

Thank you for helping improve **QMT-SMC Platform**! Please read the guidelines below before opening an issue or pull request.

## Repository Layout

| Path | Stack | Responsibility |
| --- | --- | --- |
| `server/` | .NET 10 (WPF + ASP.NET Core 10 + SignalR + Dapper + MySQL 8) | Multi-account control server, HMAC/Nonce auth, CSRC 2025-07-07 compliance tracker, webhook alerting, reconciler, embedded static SPA (`server/wwwroot/`) |
| `web/` | React 19 + TypeScript + Vite 6 + Tailwind v4 + KLineChart + ECharts | Modern trading terminal SPA (`HashRouter`, built into `server/wwwroot/`) |
| `client/` | Python 3 (QMT built-in `#coding:gbk`, pure ASCII, stdlib only) | In-QMT SMC/ICT execution engine, adaptive chase, local rate guardrails, `fetch_bars` responder |
| `mcp/` | Python 3 stdlib (STDIO JSON-RPC 2.0) | Strictly **read-only** MCP server for AI assistants |
| `tools/` | Python 3 stdlib | Standalone offline A-share SMC/ICT backtest CLI reusing `client/xbysmc_client.py` |
| `tests/` | xUnit (`.NET 10`) + `unittest` (Python) + Vitest (`web/src/__tests__/`) | Automated unit test suites run in CI |

## Hard Engineering Invariants

1. **Zero secrets or real broker data**: Never commit `appsettings.json`, API keys, webhook tokens, passwords, real account IDs, or private server IPs. Gitleaks `v8.30.1` runs on every PR.
2. **Pure ASCII QMT client**: `client/xbysmc_client.py` uses `#coding:gbk` to stay compatible with legacy broker QMT runtimes. Keep it **100% pure ASCII** with **zero third-party imports** (verified by `TestClientHygiene.test_pure_ascii_source`).
3. **In-memory CSRF token**: `web/src/lib/http.ts` must keep the CSRF token strictly in module memory — never in `localStorage` or `sessionStorage`.
4. **Read-only MCP**: `mcp/qmt_mcp_server.py` must **never** expose order placement, cancellation, config mutation, or kill-switch tools (verified by `ReadOnlyMcpServerTests`).
5. **Backward-compatible SQL schema**: Preserve existing MySQL migration compatibility (`001`–`030`) and the internal `XbyFund` namespace.
6. **Subpath-safe frontend routing**: Use `HashRouter` (`base: './'`) so reloading deep routes works on both root URLs and reverse-proxy subpaths.

## Local Verification Before Opening a PR

Run all three test suites from the repository root:

```bash
# 1. React 19 / TypeScript build & Vitest (updates server/wwwroot/)
pnpm --dir web install --frozen-lockfile
pnpm --dir web build
pnpm --dir web test

# 2. Python compile check & unit tests
python -m py_compile client/xbysmc_client.py client/probe_model.py mcp/qmt_mcp_server.py tools/offline_backtest.py
python -m unittest discover -s tests/client -v

# 3. .NET 10 build & xUnit tests (Windows)
dotnet test QmtSmc.sln -c Release --nologo -v minimal
```

## Pull Request Checklist

- Keep changes focused and minimal; explain **why** in the PR body.
- Separate real QMT/MySQL verification from offline unit/mock checks — never claim live broker testing unless actually observed.
- Update docs (`README.md` / `README_EN.md` / `CHANGELOG.md`) when adding user-facing features or configuration keys.
- Ensure all 4 GitHub Actions jobs pass (`web-frontend`, `dotnet-windows`, `python-client`, `secret-scan`).

## Security Vulnerabilities

Please do **not** file public issues for security vulnerabilities. Use GitHub's Private Vulnerability Reporting (`Security` tab) or review [SECURITY.md](SECURITY.md) if present.
