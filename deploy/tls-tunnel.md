# 跨机加密传输指引（TLS / VPN 隧道）

由于部分券商大 QMT 内置 Python 环境对标准库启用了**模块文件 MD5 白名单**，未申报白名单的 `ssl` / `urllib` 模块会被禁止 `import`，因此 `client/xbysmc_client.py` 底层仅依赖 `socket` 发起 HTTP/1.1 请求。

**严禁将明文 HTTP（默认端口 `8899`）直接暴露在公网上！** 当 QMT 客户端与服务端不在同一台机器时，请采用以下任一加密方案：

## 方案 A（推荐）：WireGuard / Tailscale 内网加密

1. 在服务端宿主机与各 QMT Windows 机器安装 Tailscale 或自建 WireGuard。
2. 服务端 `appsettings.json` 将 `ApiBindAddress` 绑定到 VPN 虚拟网卡 IP（而非 `0.0.0.0`），Windows 防火墙仅放行 VPN 网段访问 `8899`。
3. QMT 客户端将 `SERVER_IP` 设为服务端 VPN IP，`SERVER_PORT` 设为 `8899`。
4. 所有注册口令、`X-Access-Key`、持仓与报单均自动经 WireGuard ChaCha20-Poly1305 隧道加密，无需改动券商 Python 白名单。

## 方案 B：本机 TLS Sidecar 转发（Caddy / stunnel / SSH）

1. 服务端前端使用 Nginx / Caddy 终止 HTTPS（TLS 1.3），仅反代 `127.0.0.1:8899`；在 `appsettings.json` 中保持 `TrustedProxies: ["127.0.0.1", "::1"]` 并设 `AllowInsecureCookies: false`。
2. 在 QMT 客户端本机运行轻量隧道（如 SSH 端口转发）：
   ```powershell
   ssh -N -L 127.0.0.1:8899:127.0.0.1:8899 user@your-server-host
   ```
   或使用 `stunnel` 将本机 `127.0.0.1:8899` 加密转发至 `https://your-domain:443`。
3. QMT 客户端继续连 `SERVER_IP = "127.0.0.1"`、`SERVER_PORT = 8899`。
