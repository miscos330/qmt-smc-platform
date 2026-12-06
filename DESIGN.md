# QMT-SMC Platform — Terminal Precision Design System (`DESIGN.md`)

> Unified UI specification for `web/` (React 19 + TypeScript + Vite + Tailwind CSS v4) serving all 4 RBAC roles (`admin`, `customer`, `advisor`, `operator` PWA).

## 1. Visual Identity & Surfaces

Two themes are supported (`data-theme="dark"` default for trading sessions; `data-theme="light"` high-contrast mode for bright-room monitoring).

### Dark Mode (Carbon-Navy OKLCH)
- `--bg`: `oklch(0.145 0.016 248)` — primary canvas
- `--bg-elevated`: `oklch(0.175 0.018 247)` — sidebar / command bar
- `--surface`: `oklch(0.205 0.020 245)` — cards / panels
- `--surface-2`: `oklch(0.245 0.021 244)` — table header / hover / secondary tiles
- `--surface-3`: `oklch(0.290 0.022 243)` — active pills / controls
- `--border`: `oklch(0.305 0.018 244)` — 1px hairline dividers
- `--border-strong`: `oklch(0.415 0.022 242)` — focused / modal boundaries

### Brand & Semantic Colors (Hard A-Share Convention)
- **Champagne Gold (sparingly for active indicator, brand emblem, primary CTA)**: `--accent: oklch(0.80 0.125 84)`
- **A-Share UP / BUY / BULL (RED — NEVER inverted)**: `--up: oklch(0.675 0.205 24)` (`#f05252` equiv.)
- **A-Share DOWN / SELL / BEAR (GREEN — NEVER inverted)**: `--down: oklch(0.715 0.160 156)` (`#22c58b` equiv.)
- **Info / Equity Curve**: `--info: oklch(0.715 0.140 238)`
- **Warning / Compliance Threshold**: `--warn: oklch(0.795 0.150 72)`

## 2. Typography & Numeric Discipline
- **UI Sans**: `"Inter", -apple-system, "PingFang SC", "Microsoft YaHei", system-ui, sans-serif`
- **Numeric Mono**: `"JetBrains Mono", "Cascadia Code", "SF Mono", ui-monospace, Consolas, monospace`
- All prices, quantities, percentages, P&L, latencies, stock symbols, and timestamps MUST use `.font-num` (`font-variant-numeric: tabular-nums lining-nums`) and right-align inside tables.

## 3. Density & Motion
- Two global densities (`data-density="comfortable"` default `14px` / row `36px`; `data-density="compact"` `12.5px` / row `28px`).
- Live price/P&L updates trigger a 300ms subtle tinted flash (`flash-up` / `flash-down`).
- Respect `@media (prefers-reduced-motion: reduce)`.

## 4. SMC / ICT Chart Overlay Palette (`KLineChart`)
- **Bullish BOS / CHoCH / MSS**: solid/dashed line `#f05252`
- **Bearish BOS / CHoCH / MSS**: solid/dashed line `#22c58b`
- **Bullish Order Block (OB)**: fill `rgba(240, 82, 82, 0.13)`, border `rgba(240, 82, 82, 0.55)`
- **Bearish Order Block (OB)**: fill `rgba(34, 197, 139, 0.13)`, border `rgba(34, 197, 139, 0.55)`
- **Fair Value Gap (FVG)**: bull fill `rgba(234, 179, 8, 0.14)` / dashed border `#eab308`; bear fill `rgba(56, 189, 248, 0.14)` / dashed border `#38bdf8`; mitigated FVG opacity halved.
- **ATR Trailing Stop**: amber step line `#f59e0b`
- **Pending FVG / Price Plan**: violet horizontal dashed trigger `#a78bfa`

## 5. Signal Interception Reason Chips
Replace unreadable low-contrast row tinting with explicit semantic pill badges:
- `bear_state`: slate (`个股看跌期`)
- `mkt_wait`: amber (`大盘闸拦截`)
- `ma`: purple (`60m均线`)
- `dma`: cyan (`日图均线`)
- `m15`: orange (`15m确认`)
- `dangling`: indigo (`悬空无仓`)
- `dup`: zinc (`重复下单`)
- `nofund`: rose-brown (`满仓无资`)

## 6. Keyboard Shortcuts
- `Ctrl+K` / `Cmd+K`: Global Command Palette (pinyin + code stock search & route jump)
- `Shift+E`: Open password-confirmed Kill-Switch modal (admin only)
- `Esc`: Close chart drawer / modal / command palette
- `R`: Refresh active query views (when no input is focused)
