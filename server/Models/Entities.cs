namespace XbyFund.Core.Models;

// 实体属性用 PascalCase，依赖 Dapper 的 MatchNamesWithUnderscores=true 映射 snake_case 列。

public sealed class User
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string Role { get; set; } = "customer";      // admin | customer
    public string? DisplayName { get; set; }
    public string? RealName { get; set; }                // 真实姓名（后台管理用）
    public string WebPasswordHash { get; set; } = "";
    public string? Account { get; set; }                 // 交易账号，仅 customer
    public string? TradingPasswordHash { get; set; }     // 交易密码哈希，仅 customer
    public DateTime? ExpireAt { get; set; }              // NULL = 不限制
    public string Status { get; set; } = "active";       // active|frozen|expired|disabled
    public bool Enabled { get; set; } = true;
    public bool MaskHoldings { get; set; }               // 持仓掩码：客户视角隐藏代码/名称
    public long CreatedAt { get; set; }
    public string? CreatedBy { get; set; }
}

public sealed class Client
{
    public string ClientId { get; set; } = "";
    public string Account { get; set; } = "";
    public string? Name { get; set; }
    public string ClientType { get; set; } = "autonomous";
    public string? AccountMasked { get; set; }
    public string? ClientVersion { get; set; }
    public string? HostInfo { get; set; }
    public bool Authorized { get; set; }
    public string Status { get; set; } = "offline";      // online|offline|disabled
    public long? LastSeen { get; set; }
    public long CreatedAt { get; set; }
}

public sealed class ClientConfig
{
    public string ClientId { get; set; } = "";
    public bool Running { get; set; }
    public decimal CapitalLimit { get; set; }
    public decimal PerStockLimit { get; set; }
    public string NoOrderAfter { get; set; } = "14:55";
    public string OfflinePolicy { get; set; } = "keep_until_close";
    public string? StockPool { get; set; }               // JSON 数组
    public string? StrategyParams { get; set; }          // JSON 对象
    public int ConfigVersion { get; set; } = 1;
    public long UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

public sealed class CommandRow
{
    public long Id { get; set; }
    public string ClientId { get; set; } = "";
    public string CmdId { get; set; } = "";
    public string Type { get; set; } = "";
    public string? Payload { get; set; }                 // JSON
    public string Status { get; set; } = "pending";      // pending|sent|acked|failed
    public string? CreatedBy { get; set; }
    public long CreatedAt { get; set; }
    public long? AckedAt { get; set; }
    public string? Result { get; set; }                  // JSON
}

public sealed class OperationLog
{
    public long Id { get; set; }
    public long? UserId { get; set; }
    public string? ClientId { get; set; }
    public string Action { get; set; } = "";
    public string? Detail { get; set; }                  // JSON
    public string? Ip { get; set; }
    public long Ts { get; set; }
}
