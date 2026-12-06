<div align="center">

<img src="docs/assets/hero-banner.png" alt="QMT-SMC Platform v2.0 Banner" width="100%" />

<br />
<br />

# QMT-SMC Platform `v2.0`

**面向 A 股实盘的 QMT / MiniQMT 多账户量化交易与风控总控台**  
*Smart Money Concepts (SMC) & ICT · KLineChart 交互式结构画线 · SignalR 实时推送 · CSRC `2025-07-07` 程序化合规护栏 · 多渠道分级告警 · 只读 MCP*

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

**简体中文** · [English](README_EN.md) · [系统架构与安全模型](docs/ARCHITECTURE.md) · [更新日志](CHANGELOG.md) · [只读 MCP 文档](mcp/README.md) · [贡献指南](CONTRIBUTING.md)

</div>

---

## 为什么做 QMT-SMC Platform？

原版券商 QMT / MiniQMT 内置编辑器适合跑单个脚本，但一旦进入**多账户实盘托管、盘中人工介入、做 T 协作、合规报撤率穿透监控**阶段，单机脚本几乎无法观测与协同。

**QMT-SMC Platform v2.0** 将「客户端纯 ASCII 策略执行引擎 + `.NET 10` 高并发中心控制端 + `React 19` 机构级暗/亮双色 Web 终端 + 只读 AI MCP 协议 + 离线研究同源回测 CLI」整合为一套开箱可部署的开源底座。

| 能力维度 | 裸写 QMT 单机脚本 | 普通简易 Web 面板 | **QMT-SMC Platform v2.0** |
| :--- | :---: | :---: | :---: |
| 多账户集中监控与授权/启停 | ✗ 手动切远程桌面 | △ 基础轮询 | **✓ SignalR 角色隔离实时推送 + 批量下发** |
| SMC / ICT K 线结构可视化 | ✗ 终端日志盲猜 | ✗ 仅折线图 | **✓ `KLineChart` 订单块 OB / FVG / BOS / CHoCH / ATR + D1 双屏** |
| CSRC `2025-07-07` 程序化合规 | ✗ 无保护易踩线 | △ 仅看单账户 | **✓ 端侧令牌桶 + 服务端穿透聚合（<300笔/秒、<20000笔/日）+ 二次密码急停** |
| 信号拦截可解释性 | ✗ 不知为何没买 | ✗ 纯流水表 | **✓ 8 类买闸拦截漏斗 + `拟真 vs 纯信号` 双曲线 + 虚拟滚动** |
| 成交三方对账与滑点归因 | ✗ Excel 手工比对 | ✗ 无 | **✓ 策略意图 vs 券商回报自动配对、不利滑点 bps/元、漏单与幽灵单** |
| 多渠道分级告警 | ✗ 盯盘 | △ 单一通道 | **✓ 飞书卡片 / 企微 / 钉钉 / Telegram / 通用 JSON + 冷却去重 + SSRF 防护** |
| 移动端做 T 协作 | ✗ 无 | △ 易误触 | **✓ 手机端 PWA + 滑动确认下单 + 声光/震动反馈** |
| AI 助手接入安全边界 | ✗ 无 | ✗ 易暴露下单 | **✓ 纯标准库 STDIO 只读 MCP（6 个 GET 查询工具，单测强制零写入）** |
| 研究与实盘代码同源 | △ 容易未来函数漂移 | ✗ 两套逻辑 | **✓ `tools/offline_backtest.py` 直接导入实盘 `SMCEngine` / `ICTEngine`** |

---

## 核心界面预览

> **数据说明**：以下全部截图均由无头 Chromium 对真实构建产物（`server/wwwroot/`）渲染采集，所有账户名（`Demo-Alpha` 等）、资金额、持仓与成交记录均为 **100% 合成演示数据**（非真实实盘账户或收益承诺）。

### 1. 交易总控台（暗色主视界） & SMC/ICT 交互式 K 线双屏抽屉

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screen-dashboard.png" alt="交易总控台 Command Center" />
      <p align="center"><sub><b>Command Center 总控台</b> — 5 分组侧边栏、<code>Ctrl+K</code> 拼音搜索、上证指数门控灯、CSRC 合规配额胶囊、<code>Shift+E</code> 急停按钮</sub></p>
    </td>
    <td width="50%">
      <img src="docs/assets/screen-kline-smc.png" alt="KLineChart SMC/ICT 双屏抽屉" />
      <p align="center"><sub><b>KLineChart SMC/ICT D1 双屏抽屉</b> — 实盘 <code>OB</code> / <code>FVG</code> 矩形、<code>BOS</code> / <code>CHoCH</code> 结构线、<code>ATR</code> 止损轨、成交钉与挂单线</sub></p>
    </td>
  </tr>
</table>

### 2. 信号拦截漏斗 & 持仓热力图（Treemap）

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screen-signals-funnel.png" alt="SMC/ICT 信号拦截漏斗" />
      <p align="center"><sub><b>SMC/ICT 信号拦截漏斗</b> — ECharts 买闸漏斗、语义化拦截标签（大盘闸/60m均线/日均线/15m确认等）、双收益对比曲线</sub></p>
    </td>
    <td width="50%">
      <img src="docs/assets/screen-positions-treemap.png" alt="持仓热力图与计划" />
      <p align="center"><sub><b>持仓与 FVG 计划台</b> — 市值/盈亏 Treemap 热力图、行业暴露环图、手动下单与条件计划单镜像</sub></p>
    </td>
  </tr>
</table>

### 3. QuantStats 多维收益报表 & 三方对账滑点归因

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screen-report-quantstats.png" alt="QuantStats 收益报表" />
      <p align="center"><sub><b>多维收益报表</b> — 净值与水下回撤同步双图、CAGR / Sharpe / Sortino / Calmar / 盈亏比 KPI 与盈亏日历热力图</sub></p>
    </td>
    <td width="50%">
      <img src="docs/assets/screen-reconcile.png" alt="三方对账与滑点归因" />
      <p align="center"><sub><b>三方对账 & 滑点归因</b> — 策略意图与券商成交自动时间窗匹配、延迟 ms、不利滑点 bps/元、漏单与幽灵单面板</sub></p>
    </td>
  </tr>
</table>

### 4. 多渠道分级告警 & 五卡风控参数

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screen-alerts.png" alt="多渠道告警机器人" />
      <p align="center"><sub><b>多渠道分级 Webhook 告警</b> — 飞书/企微/钉钉/Telegram/JSON、P0/P1/P2 分级、Token 自动掩码、冷却去重与投递日志</sub></p>
    </td>
    <td width="50%">
      <img src="docs/assets/screen-risk-config.png" alt="资金与风控参数配置" />
      <p align="center"><sub><b>五卡语义化风控配置</b> — 30+ 策略/合规参数分组、一键预设（保守/均衡/进取）与保存前字段级 Diff 确认</sub></p>
    </td>
  </tr>
</table>

### 5. 亮色主题 & 移动端做 T 操作员 PWA

<table>
  <tr>
    <td width="72%">
      <img src="docs/assets/screen-light-mode.png" alt="亮色主题总控台" />
      <p align="center"><sub><b>亮色模式（Light Theme）</b> — 面向白天强光交易室优化的纸白/低眩光高对比度配色，遵循 A 股红涨绿跌语义</sub></p>
    </td>
    <td width="28%">
      <img src="docs/assets/screen-operator-pwa.png" alt="移动端做T PWA" />
      <p align="center"><sub><b>移动端做 T PWA</b> — 滑动确认防误触、声光震动反馈、实时持仓同步</sub></p>
    </td>
  </tr>
</table>

---

## 系统架构

```mermaid
flowchart LR
  subgraph QMT["券商 QMT / MiniQMT 终端"]
    C1["xbysmc_client.py<br/>纯 ASCII · #coding:gbk<br/>SMC/ICT + 自适应追单 + 端侧限速"]
  end

  subgraph SRV["QmtSmcServer (.NET 10 WPF + ASP.NET Core 10)"]
    AUTH["HMAC-SHA256 + NonceCache"]
    CTRL["Client / Web / Market / Alerts API"]
    HUB["SignalR Hub (/hubs/terminal)"]
    COMP["RiskComplianceTracker<br/>同实控人穿透聚合"]
    BARS["MarketBarsService<br/>QMT 优先 + 公开行情降级"]
    RECON["OrderReconciler<br/>时间窗匹配与滑点归因"]
    ALERT["AlertWebhookService<br/>冷却去重 + SSRF 防护"]
    DB[(MySQL 8<br/>按月分区表)]
  end

  subgraph UI["多端入口"]
    WEB["React 19 + TS SPA<br/>管理员 / 客户 / 投顾 / 做T PWA"]
    MCP["mcp/qmt_mcp_server.py<br/>只读 STDIO MCP (6 Tools)"]
    BOT["飞书 / 企微 / 钉钉 / Telegram"]
  end

  C1 <-->|"签名认证 + 60s 窗口"| AUTH --> CTRL
  CTRL <--> DB
  CTRL --> HUB --> WEB
  CTRL --> COMP
  CTRL --> BARS
  CTRL --> RECON
  CTRL --> ALERT --> BOT
  WEB <-->|"Cookie + 内存 CSRF"| CTRL
  MCP -->|"GET-only 只读会话"| CTRL
```

更多安全边界、SignalR 组隔离、双源 K 线降级与数据库分区细节请查阅 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。

---

## 核心特性一览

- **SMC / ICT 策略执行引擎（`client/xbysmc_client.py` `v2026.12.06.224`）**
  - 严格保持 **100% 纯 ASCII（`#coding:gbk`）与零第三方依赖**，直接兼容券商内置旧版 QMT Python 环境。
  - 支持内部/波段 `BOS` / `CHoCH`、看涨/看跌 `Order Block`（含 Breaker 翻转）、3 根 K 线 `FVG` 失衡区、多周期门控（上证指数日线 + 个股日线 + 60m/日线均线 + 15m 确认）、`ATR(14)` 移动止损、5 日新高分档止盈与自动做 T。
  - 完整适配 A 股交易规则：主板/创业板 100 股整手、科创板 `688/689` 最低 200 股起买、清仓保留零股（`normalize_order_qty`）、自适应追单步长与 `±2%` 价格笼子钳制。
- **CSRC `2025-07-07` 程序化交易合规护栏**
  - 端侧 `ComplianceGuard` + 服务端 `RiskComplianceTracker` 双层防护，按「同一实际控制人穿透」聚合全账户每秒报撤峰值（阈值 `<300` 笔/秒）、日累计报撤总量（`<20,000` 笔/日）与撤单率预警/硬拦截。
  - 一键全局/单户 **Kill-Switch 紧急急停**（快捷键 `Shift+E`）、**全撤指令** 与 **解除急停**，全部强制管理员二次密码验证、审计入库、SignalR 实时广播与 P0/P1 Webhook 推送。
- **多角色与纵深安全**
  - **HMAC-SHA256 + QueryString 签名 + 有界 `NonceCache`** 防重放与 OOM；请求体上限 `4 MiB`。
  - **严格内存态 CSRF Token**（`web/src/lib/http.ts`，零 `localStorage`/`sessionStorage` 存储），覆盖所有变更接口及 `/hubs/terminal/negotiate`。
  - **四角色隔离**：`admin`（总控台）、`customer`（客户看板，支持 `mask_holdings` 递归代码/名称脱敏并封堵 K 线侧信道 `403`）、`advisor`（脱敏投顾门户）、`operator`（移动端做 T PWA）。
  - **DeepSeek AI 选股安全默认**：无硬编码密钥，默认关闭本地 CLI 子进程执行（`EnableCliRunner=false`），防路径穿越 `SafeJoinInDir`。
- **多渠道分级告警（`AlertWebhookService`）**
  - 原生格式化飞书交互卡片（红/橙/蓝分级）、企业微信 Markdown、钉钉 Markdown、Telegram Bot 与通用 JSON；持久化在既有 `settings` 表（零 SQL 迁移风险）。
  - 内置 `(channel, dedupKey)` 冷却去重防告警风暴、Token 自动掩码、SSRF 校验（拦截 `169.254.0.0/16`、`fe80::` 与云元数据主机）。
- **三方成交对账与滑点归因（`OrderReconciler`）**
  - 按 `(client_id, symbol, side)` 在可调时间窗（`±5/10/30/60` 分钟）内将策略意图单与券商真实成交回报自动配对，量化执行延迟、不利滑点（bps / 元）、数量差异、漏单与幽灵单。
- **只读 AI MCP Server（`mcp/qmt_mcp_server.py`）**
  - 纯 Python 标准库 STDIO JSON-RPC 2.0，可直接接入 Claude Desktop / Cursor / Antigravity / Codex 查询资产、客户端、持仓、合规配额、信号与 K 线结构，**绝不暴露任何下单/撤单/急停写入接口**。
- **同源离线回测 CLI（`tools/offline_backtest.py`）**
  - 无需启动 QMT 即可直接导入实盘 `SMCEngine` / `ICTEngine` / `normalize_order_qty` 回放 CSV K 线，精确模拟 A 股 T+1、科创板 200 股起买、佣金（最低 5 元）、卖出印花税（0.05%）与双边滑点。

---

## 目录结构

```text
qmt-smc-platform/
├── server/                 # .NET 10 WPF + ASP.NET Core 10 + SignalR + Dapper + MySQL 8
│   ├── Controllers/        # ClientApi / WebData / Market / AlertsAndReconcile / Auth
│   ├── Hubs/               # TerminalHub (/hubs/terminal) 角色隔离实时推送
│   ├── Security/           # HmacAuthenticator / NonceCache / CsrfGuard / LoginThrottle / DataMasker
│   ├── Services/           # RiskComplianceTracker / MarketBarsService / SmcStructureAnalyzer / AlertWebhookService / OrderReconciler
│   └── wwwroot/            # Vite 构建产物（嵌入式单页应用，开箱即用）
├── web/                    # React 19 + TypeScript + Vite 6 + Tailwind v4 + KLineChart + ECharts
├── client/                 # QMT / MiniQMT 内置 Python 策略客户端 (#coding:gbk, 纯 ASCII)
├── mcp/                    # 只读 STDIO MCP Server (纯 Python 标准库)
├── tools/                  # 离线 A 股 SMC/ICT 回测 CLI (同源复用 client 引擎)
├── tests/                  # .NET 10 xUnit + Python unittest (前端 Vitest 在 web/src/__tests__)
└── docs/                   # 架构文档与演示截图资源
```

---

## 快速开始

### 环境要求

- **服务端**：Windows 10/11 (x64)、[.NET 10 SDK](https://dotnet.microsoft.com/)、MySQL 8.0+
- **前端开发（可选，仓库已包含预构建 `server/wwwroot/`）**：Node.js 22+、`pnpm` 12
- **策略客户端**：券商 QMT / MiniQMT（Windows，内置 Python 3）
- **MCP / 离线回测**：任意平台 Python 3.10+（零第三方依赖）

### 1. 配置并启动服务端

```powershell
# 克隆仓库
git clone https://github.com/miscos330/qmt-smc-platform.git
cd qmt-smc-platform

# 复制配置模板（appsettings.json 已在 .gitignore 中，严禁提交真实密钥）
Copy-Item server\appsettings.example.json server\appsettings.json
```

编辑 `server\appsettings.json`，填入你的 MySQL 8 连接串，以及**至少 8 位**的首次初始化管理员密码 `DefaultAdminPassword`（首次启动若无管理员且密码不足 8 位会主动 fail-closed 退出；`DefaultAccessKey` 留空将自动生成 128 位随机接入密钥）。

```powershell
# 构建并启动控制端（WPF 托盘窗口 + 内嵌 ASP.NET Core Web/SignalR 服务）
dotnet build QmtSmc.sln -c Release
dotnet run --project server\XbyFund.csproj -c Release
```

启动后在浏览器访问 `http://127.0.0.1:8899`（公网部署强烈建议前置 Nginx / Caddy HTTPS 反向代理，并正确配置 `TrustedProxies` 与 `CookieSecurePolicy`）。

### 2. 前端开发与重建（可选）

```bash
cd web
pnpm install --frozen-lockfile
pnpm dev        # 本地热更新开发
pnpm build      # TypeScript 校验并输出到 ../server/wwwroot/
pnpm test       # 运行 Vitest 单测
```

### 3. 接入 QMT 客户端

1. 在管理员后台 **「备份恢复与接入密钥」** 中复制自动生成的 `access_key`。
2. 在券商 QMT 策略编辑器中新建策略并粘贴 [client/xbysmc_client.py](client/xbysmc_client.py)。
3. 按文件顶部配置块填入你的服务端地址、资金账号与接入密钥（建议使用环境变量或本地未托管配置，切勿外泄），先在**仿真/模拟账户**验证心跳、行情 `fetch_bars` 与信号上报，再评估实盘授权。

### 4. 启动只读 MCP Server（可选）

详见 [mcp/README.md](mcp/README.md)，以 STDIO 模式接入任意支持 MCP 的 AI 客户端：

```json
{
  "mcpServers": {
    "qmt-smc-readonly": {
      "command": "python",
      "args": ["E:/Repos/qmt-smc-platform/mcp/qmt_mcp_server.py"],
      "env": {
        "QMT_SERVER_URL": "http://127.0.0.1:8899",
        "QMT_USERNAME": "your_readonly_user",
        "QMT_PASSWORD": "your_password"
      }
    }
  }
}
```

### 5. 运行同源离线回测 CLI（无需 QMT）

```bash
python tools/offline_backtest.py \
  --csv path/to/600519_60m.csv \
  --symbol 600519.SH \
  --capital 500000 \
  --slippage-bps 5 \
  --atr-mult 2.0 \
  --json-out result.json
```

CSV 支持 `timestamp` / `datetime` / `date` / `time` + `open,high,low,close,volume` 列（支持 `YYYY-MM-DD`、`YYYY-MM-DD HH:MM:SS`、`YYYYMMDD` 与 13 位毫秒时间戳）。

---

## 自动化测试与安全扫描

CI 工作流（[.github/workflows/ci.yml](.github/workflows/ci.yml)）在每次 push / PR 自动执行 4 项门禁：

```bash
# 1. React 19 / TypeScript 构建 & Vitest (6 tests)
pnpm --dir web build && pnpm --dir web test

# 2. Python 语法编译 & unittest (17 tests: 整手/科创200股/纯ASCII/合规/MCP只读/离线回测)
python -m py_compile client/xbysmc_client.py client/probe_model.py mcp/qmt_mcp_server.py tools/offline_backtest.py
python -m unittest discover -s tests/client -v

# 3. .NET 10 Release 构建 & xUnit (12 tests: HMAC/Nonce/CSRF/限流/脱敏/合规/SMC结构/告警SSRF/对账滑点)
dotnet test QmtSmc.sln -c Release --nologo -v minimal

# 4. Gitleaks v8.30.1 全历史 + 工作区密钥扫描
```

---

## 路线图（Roadmap）

- [x] **v2.0.0 Phase 0–2**：React 19 + TS + Tailwind v4 重构、`KLineChart` SMC/ICT 双屏抽屉、SignalR 实时推送、QuantStats 报表、CSRC `2025-07-07` 合规护栏、移动端做 T PWA
- [x] **v2.0.0 Phase 3–4**：飞书/企微/钉钉/Telegram 多渠道分级告警、三方成交对账与滑点归因、只读 STDIO MCP Server、同源离线回测 CLI
- [ ] **v2.1**：多标的组合级离线回测与参数网格/Walk-Forward 样本外验证
- [ ] **v2.2**：Docker Compose 服务端无头 Linux 部署模式（剥离 WPF 托盘宿主的纯 WebAPI 镜像）
- [ ] **v2.3**：可插拔行情适配层（支持本地 HDF5 / Parquet / AkShare 历史数据无缝灌库）

---

## 风险提示与免责声明

> [!WARNING]
> 本项目仅用于**量化系统工程架构学习、个人研究与技术交流**，不构成任何证券投资建议、收益承诺或合规法律意见。
> - 证券及程序化交易具有显著市场风险、技术故障风险与滑点/流动性风险，历史回测或演示截图结果**绝不代表**未来实盘表现。
> - 在接入真实券商资金账户前，请务必自行在仿真环境充分验证策略逻辑、风控阈值与券商 QMT 接口版本兼容性，并确保严格遵守中国证监会及沪深北交易所关于程序化交易报告与管理的最新监管规定。
> - 依据 [Apache License 2.0](LICENSE) 第 7、8 条，作者与贡献者不对因使用或无法使用本软件而导致的任何直接或间接资金损失承担责任。

---

## 参与贡献与开源协议

欢迎提交 Issue、Feature Request 或 Pull Request！提交前请先阅读 [CONTRIBUTING.md](CONTRIBUTING.md) 与 [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)。

本项目基于 **[Apache License 2.0](LICENSE)** 开源。如果这个项目对你的 QMT 工程实践有帮助，欢迎点一颗 **Star ⭐** 支持持续维护！

<div align="center">
  <a href="https://star-history.com/#miscos330/qmt-smc-platform&Date">
    <img src="https://api.star-history.com/svg?repos=miscos330/qmt-smc-platform&type=Date&theme=dark" alt="Star History Chart" width="680" />
  </a>
</div>
