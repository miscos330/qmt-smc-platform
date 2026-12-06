using Microsoft.Extensions.Options;
using MySqlConnector;
using XbyFund.Core.Options;

namespace XbyFund.Data;

/// <summary>
/// 按 ServerOptions 建 MySQL 连接。
/// - Open()：连到目标业务库 XBYFUND（业务用）。
/// - OpenServer()：连不带 Database 的服务器连接（建库用）。
/// </summary>
public sealed class MySqlConnectionFactory
{
    private readonly ServerOptions _opt;

    public MySqlConnectionFactory(IOptions<ServerOptions> opt) => _opt = opt.Value;

    public string DatabaseName => _opt.DatabaseName;

    private string BuildConnString(bool includeDatabase)
    {
        var b = new MySqlConnectionStringBuilder(_opt.MySqlConnectionString)
        {
            CharacterSet = "utf8mb4"
        };
        if (includeDatabase)
            b.Database = _opt.DatabaseName;
        else
            b.Database = "";   // 连服务器（不指定库），用于 CREATE DATABASE
        return b.ConnectionString;
    }

    /// <summary>连接到业务库（XBYFUND）。</summary>
    public async Task<MySqlConnection> OpenAsync(CancellationToken ct = default)
    {
        var conn = new MySqlConnection(BuildConnString(includeDatabase: true));
        await conn.OpenAsync(ct);
        return conn;
    }

    /// <summary>连接到 MySQL 服务器（不指定库），用于建库。</summary>
    public async Task<MySqlConnection> OpenServerAsync(CancellationToken ct = default)
    {
        var conn = new MySqlConnection(BuildConnString(includeDatabase: false));
        await conn.OpenAsync(ct);
        return conn;
    }
}
