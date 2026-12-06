# Security Policy & Design Invariants

## 凭据管理红线

- **严禁提交**：`server/appsettings.json`、DeepSeek API Key、MySQL 密码、管理员口令、券商资金账号、`X-Access-Key` 均不得硬编码进源码或提交到 Git。
- **首启强校验**：当数据库无 `admin` 账号且 `XbyFund:DefaultAdminPassword` 为空或少于 8 位时，服务端拒绝启动。
- **环境变量覆盖**：推荐使用 `XbyFund__MySqlConnectionString`、`XbyFund__DefaultAdminPassword`、`DEEPSEEK_API_KEY`。
- **历史备份凭据提醒**：如果此前在本地备份中存在明文 DeepSeek Key、复用 MySQL/管理员密码或弱 4 位交易密码，请务必立即在对应控制台轮换。

## 已落地的安全不变量（P0 + P1）

1. **客户端 API 鉴权**：`X-Access-Key`（常量时间比对）→ 请求体大小上限（默认 `4 MiB`，超限 `413`）→ HKDF-SHA256 派生 HMAC-SHA256 验签（**包含 `QueryString`**）→ 验签通过后再写入有界 `NonceCache`（`100,000` 上限，含 `client_id` 隔离）。
2. **Web 会话与 CSRF**：`HttpOnly; SameSite=Strict` Cookie（公网 HTTPS 部署请设 `AllowInsecureCookies=false`）+ 加密 Cookie Claim 绑定的 **纯内存 CSRF Token**（`server/wwwroot/js/security.js`，绝不写入 `localStorage` / `sessionStorage`）。
3. **登录防爆破与限流**：按 `(IP, 归一化小写用户名)` 计数且过期归零的有界 `LoginThrottle`，叠加 ASP.NET Core 固定窗口限流（`auth` `20/min`、`web` `240/min`、`client` `600/min`）。
4. **防宿主机命令执行（CLI Gate）**：`DeepSeekService` 本机 CLI 子进程模式默认关闭（`EnableCliRunner=false`）；命令模板仅允许从本机 `appsettings.json` 读取，Web API 禁止改写；结果文件名经 `SafeJoinInDir` 防路径穿越。
5. **反代头信任白名单**：`ForwardedHeaders` 仅信任 `TrustedProxies`（默认 `127.0.0.1`、`::1`）；本机回调 `/api/web/deepseek/job/notify` 需同时满足回环 IP 与进程级随机 `NotifyToken`。
6. **全接口持仓掩码**：开启 `mask_holdings` 的客户账号在 `positions`、`orders`、`plans`、`scan`、`signals`、`dayt`、`report/symbols`、`report/positions`、`orders/search` 均统一经 `DataMasker` 脱敏。
7. **XSS 防护与安全响应头**：`admin.html` 关键表格全面接入 `escHtml()` 并移除 `onclick` 内联原始 `JSON.stringify`；服务端下发 `X-Content-Type-Options: nosniff`、`X-Frame-Options: DENY`、`Referrer-Policy: no-referrer`。
8. **高危风控二次确认**：`kill-switch`、`cancel-all`、`resume` 均要求管理员重新输入密码并通过 BCrypt 校验后执行。
