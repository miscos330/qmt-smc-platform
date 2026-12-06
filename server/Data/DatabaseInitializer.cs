using System.IO;
using System.Reflection;
using Dapper;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using XbyFund.Core.Options;
using XbyFund.Core.Security;

namespace XbyFund.Data;

/// <summary>
/// 数据库自动初始化（需求 §2.6，全程幂等）：
///  1) 建库 CREATE DATABASE IF NOT EXISTS XBYFUND；
///  2) 按嵌入式 Sql/*.sql 顺序跑迁移，记 schema_migrations；
///  3) 种子默认管理员（无 admin 时）；
///  4) 首启自检（关键表存在性）。
/// </summary>
public sealed class DatabaseInitializer
{
    private static readonly string[] RequiredTables =
    {
        "users", "clients", "client_config", "commands", "user_client_map",
        "signals", "scan_snapshots", "positions", "orders", "account_snapshots",
        "client_logs", "operation_logs", "connection_events", "schema_migrations",
        "stock_picks", "pool_change_log", "strategy_rounds"
    };

    private readonly MySqlConnectionFactory _factory;
    private readonly ServerOptions _opt;
    private readonly ILogger<DatabaseInitializer> _log;

    public DatabaseInitializer(MySqlConnectionFactory factory,
        Microsoft.Extensions.Options.IOptions<ServerOptions> opt,
        ILogger<DatabaseInitializer> log)
    {
        _factory = factory;
        _opt = opt.Value;
        _log = log;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await CreateDatabaseIfMissingAsync(ct);

        await using var conn = await _factory.OpenAsync(ct);
        await EnsureMigrationsTableAsync(conn, ct);
        await RunPendingMigrationsAsync(conn, ct);
        await SeedDefaultAdminAsync(conn, ct);
        await SelfCheckAsync(conn, ct);

        _log.LogInformation("数据库初始化完成：库={Db}", _factory.DatabaseName);
    }

    private async Task CreateDatabaseIfMissingAsync(CancellationToken ct)
    {
        await using var server = await _factory.OpenServerAsync(ct);
        var sql = $"CREATE DATABASE IF NOT EXISTS `{_factory.DatabaseName}` " +
                  "CHARACTER SET utf8mb4 COLLATE utf8mb4_general_ci;";
        await server.ExecuteAsync(new CommandDefinition(sql, cancellationToken: ct));
        _log.LogInformation("已确保数据库存在：{Db}", _factory.DatabaseName);
    }

    private static async Task EnsureMigrationsTableAsync(MySqlConnection conn, CancellationToken ct)
    {
        const string sql = """
        CREATE TABLE IF NOT EXISTS schema_migrations (
          version VARCHAR(64) NOT NULL,
          applied_at BIGINT NOT NULL,
          PRIMARY KEY (version)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
        """;
        await conn.ExecuteAsync(new CommandDefinition(sql, cancellationToken: ct));
    }

    private async Task RunPendingMigrationsAsync(MySqlConnection conn, CancellationToken ct)
    {
        var applied = (await conn.QueryAsync<string>(
            new CommandDefinition("SELECT version FROM schema_migrations", cancellationToken: ct)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (version, script) in LoadEmbeddedMigrations())
        {
            if (applied.Contains(version))
            {
                _log.LogDebug("迁移已应用，跳过：{Version}", version);
                continue;
            }

            _log.LogInformation("应用迁移：{Version}", version);
            await using var tx = await conn.BeginTransactionAsync(ct);
            try
            {
                await conn.ExecuteAsync(new CommandDefinition(script, transaction: tx, cancellationToken: ct));
                await conn.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO schema_migrations (version, applied_at) VALUES (@v, @t)",
                    new { v = version, t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
                    transaction: tx, cancellationToken: ct));
                await tx.CommitAsync(ct);
            }
            catch
            {
                try { await tx.RollbackAsync(CancellationToken.None); } catch { /* preserve original exception */ }
                throw;
            }
        }
    }

    /// <summary>读嵌入式 Sql/*.sql，按文件名（版本）升序返回 (version, scriptText)。</summary>
    private static IEnumerable<(string Version, string Script)> LoadEmbeddedMigrations()
    {
        var asm = typeof(DatabaseInitializer).Assembly;
        const string marker = ".Sql.";
        var names = asm.GetManifestResourceNames()
            .Where(n => n.Contains(marker, StringComparison.Ordinal) &&
                        n.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.Ordinal);

        foreach (var name in names)
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            // 版本 = 文件名去扩展名（如 "001_init"）
            var fileName = name[(name.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..];
            var version = fileName.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
                ? fileName[..^4] : fileName;
            yield return (version, text);
        }
    }

    private async Task SeedDefaultAdminAsync(MySqlConnection conn, CancellationToken ct)
    {
        var adminCount = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM users WHERE role='admin'", cancellationToken: ct));
        if (adminCount > 0)
        {
            _log.LogDebug("已存在管理员，跳过种子");
            return;
        }

        var adminUser = string.IsNullOrWhiteSpace(_opt.DefaultAdminUsername) ? "admin" : _opt.DefaultAdminUsername.Trim();
        var adminPass = _opt.DefaultAdminPassword ?? "";
        if (adminPass.Length < 8)
            throw new InvalidOperationException(
                "首次启动数据库中尚无管理员账号：请在 appsettings.json（XbyFund:DefaultAdminPassword）或环境变量 XbyFund__DefaultAdminPassword 中配置至少 8 位强密码。");

        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO users (username, role, display_name, web_password_hash, status, enabled, created_at, created_by)
            VALUES (@username, 'admin', @display, @hash, 'active', 1, @now, 'system')
            """,
            new
            {
                username = adminUser,
                display = "系统管理员",
                hash = PasswordHasher.Hash(adminPass),
                now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            },
            cancellationToken: ct));

        _log.LogInformation("已写入默认管理员：{User}", adminUser);
    }

    private async Task SelfCheckAsync(MySqlConnection conn, CancellationToken ct)
    {
        var present = (await conn.QueryAsync<string>(new CommandDefinition(
            """
            SELECT table_name FROM information_schema.tables
            WHERE table_schema = @db
            """,
            new { db = _factory.DatabaseName }, cancellationToken: ct)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = RequiredTables.Where(t => !present.Contains(t)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException("数据库自检失败，缺表：" + string.Join(", ", missing));

        _log.LogInformation("数据库自检通过，{N} 张表齐全", RequiredTables.Length);
    }
}
