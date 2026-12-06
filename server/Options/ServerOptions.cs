namespace XbyFund.Core.Options;

/// <summary>2025-07-07 沪深北交易所《程序化交易管理实施细则》合规阈值（高频线：300 笔/秒、20,000 笔/日）。</summary>
public sealed class ComplianceOptions
{
    public int PerSecondWarn { get; set; } = 50;
    public int PerSecondHard { get; set; } = 150;
    public int DailyWarn { get; set; } = 12_000;
    public int DailyHard { get; set; } = 18_000;
    public double CancelRatioWarn { get; set; } = 0.60;
    public double CancelRatioHard { get; set; } = 0.80;
}

/// <summary>
/// 服务端全局配置（来自 appsettings.json 的 "XbyFund" 节，可被环境变量 XbyFund__* 覆盖）。
/// 严禁在代码中硬编码任何真实密钥、数据库密码或管理员口令。
/// </summary>
public sealed class ServerOptions
{
    public const string SectionName = "XbyFund";

    /// <summary>MySQL 连接串，必须在 appsettings.json 或环境变量 XbyFund__MySqlConnectionString 中配置。</summary>
    public string MySqlConnectionString { get; set; } = "";

    /// <summary>目标库名（首启不存在则自动创建）。</summary>
    public string DatabaseName { get; set; } = "QMT_SMC";

    /// <summary>客户端 API 与 Web 控制台监听端口。</summary>
    public int ApiPort { get; set; } = 8899;

    /// <summary>监听地址（默认 127.0.0.1 仅本机；经反向代理或 VPN 放开时显式配置）。</summary>
    public string ApiBindAddress { get; set; } = "127.0.0.1";

    /// <summary>心跳超时秒数：超过则标记离线（默认 3×心跳周期）。</summary>
    public int HeartbeatTimeoutSec { get; set; } = 90;

    /// <summary>HMAC 时间戳允许时差（秒）。</summary>
    public int SignatureSkewSec { get; set; } = 300;

    /// <summary>首次启动（库中无 admin 时）写入的默认管理员用户名。</summary>
    public string DefaultAdminUsername { get; set; } = "admin";

    /// <summary>首次启动管理员口令（留空且库中无 admin 时将拒绝启动，防止空口令暴露）。</summary>
    public string DefaultAdminPassword { get; set; } = "";

    /// <summary>默认接入密钥（留空时首启自动生成 128-bit 随机密钥并落库）。</summary>
    public string DefaultAccessKey { get; set; } = "";

    /// <summary>本机 HTTP 调试允许非 HTTPS Cookie；公网 HTTPS 反代部署请设为 false。</summary>
    public bool AllowInsecureCookies { get; set; } = true;

    /// <summary>
    /// 是否允许 DeepSeek 本机 CLI 子进程模式（默认 false 禁用以防宿主命令执行风险；
    /// 即使开启，Web 端也禁止修改命令模板）。
    /// </summary>
    public bool EnableCliRunner { get; set; } = false;

    /// <summary>CLI 模式下允许的固定命令模板（仅从本机配置文件/环境变量读取，不接受 Web 修改）。</summary>
    public string CliCommandTemplate { get; set; } = "";

    /// <summary>客户端单次上报请求体上限（字节，默认 4 MiB）。</summary>
    public long MaxClientBodyBytes { get; set; } = 4L * 1024 * 1024;

    /// <summary>受信任反向代理 IP / CIDR 白名单（默认仅回环地址，防止伪造 X-Forwarded-For）。</summary>
    public string[] TrustedProxies { get; set; } = new[] { "127.0.0.1", "::1" };

    /// <summary>程序化交易合规监控阈值。</summary>
    public ComplianceOptions Compliance { get; set; } = new();

    /// <summary>无在线 QMT 客户端或拉取超时时，是否允许回退东财公开复权 K 线用于图表展示。</summary>
    public bool EnablePublicMarketFallback { get; set; } = true;

    /// <summary>向在线 QMT 客户端请求实时 K 线（fetch_bars）的等待超时（毫秒，默认 3500）。</summary>
    public int MarketBarsTimeoutMs { get; set; } = 3500;

    /// <summary>开发联调用：首启自动建演示客户账户（生产保持 false）。</summary>
    public bool SeedDemoCustomer { get; set; }
    public string DemoUsername { get; set; } = "demo";
    public string DemoAccount { get; set; } = "";
    public string DemoTradingPassword { get; set; } = "";
    public string DemoWebPassword { get; set; } = "";
}
