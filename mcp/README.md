# QMT-SMC 只读 MCP Server (`mcp/qmt_mcp_server.py`)

纯 Python 3 标准库实现的 **Model Context Protocol (STDIO JSON-RPC 2.0)** 只读适配器，**零第三方依赖**，让 Claude Desktop、Cursor、Antigravity、Codex 等 AI 工具用自然语言直接盘中查询：

| 工具名 | 说明 | 权限 |
| :--- | :--- | :---: |
| `qmt_get_fleet_summary` | 全局总资产、当日/累计盈亏、在线终端数 | 只读 |
| `qmt_list_clients` | 客户端在线状态、版本、RTT 延迟、授权与运行开关 | 只读 |
| `qmt_get_positions` | 持仓明细与账户汇总（严格继承 `DataMasker` 掩码） | 只读 |
| `qmt_get_compliance` | 2025-07-07 合规实时速率、当日报撤总量、撤单率与急停状态 | 管理员只读 |
| `qmt_get_signals` | 近期 SMC/ICT 策略信号与上证指数风控闸状态 | 只读 |
| `qmt_get_market_bars` | `OHLCV` 摘要 + 活跃 `OB`/`FVG` 区间 + `BOS`/`CHoCH` 结构 + `ATR` | 只读 |

> **安全边界**：本 MCP Server **严格不暴露任何下单、改参数、删数据或急停写入接口**；凭据仅通过环境变量读取，不落盘、不输出日志。

## 接入配置示例（Claude Desktop / Cursor / Antigravity）

```json
{
  "mcpServers": {
    "qmt-smc": {
      "command": "python",
      "args": ["/path/to/qmt-smc-platform/mcp/qmt_mcp_server.py"],
      "env": {
        "QMT_SERVER_URL": "http://127.0.0.1:8899",
        "QMT_USERNAME": "your_username",
        "QMT_PASSWORD": "CHANGE_ME_STRONG_PASSWORD"
      }
    }
  }
}
```
