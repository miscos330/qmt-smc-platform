using System.Text;
using Dapper;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace XbyFund.Data;

/// <summary>
/// 按月分区 + 归档（单库方案，需求：留存 + 快速查询）。
/// 对高频时序表 account_snapshots(bar_time) / client_logs(ts) 做 RANGE 月分区：
///   - 查询按时间分区裁剪，快；
///   - 留存=按分区归档(INSERT 到 *_archive)后 DROP PARTITION，秒级、不锁全表。
/// 分区列必须进每个唯一键 → 主键改为 (id, 时间列)（id 仍首列，兼容 AUTO_INCREMENT）。
/// 数据量小时迁移瞬时；幂等：已分区则只补未来月份。
/// 在 DatabaseInitializer 之后启动时调用一次。
/// </summary>
public sealed class PartitionService
{
    // 仅对真正高频增长的时序表分区；orders 因 ON DUPLICATE KEY 去重依赖 (client_id,order_ref) 唯一键，不分区。
    private static readonly (string Table, string Col)[] Tables =
    {
        ("account_snapshots", "bar_time"),
        ("client_logs", "ts"),
    };
    private const int StartYear = 2025, StartMonth = 1;   // 初次建分区起点
    private const int FutureMonths = 3;                   // 预建到当前月+3

    private readonly MySqlConnectionFactory _f;
    private readonly ILogger<PartitionService> _log;
    public PartitionService(MySqlConnectionFactory f, ILogger<PartitionService> log) { _f = f; _log = log; }

    private static long MonthStartMs(DateTime d) =>
        new DateTimeOffset(new DateTime(d.Year, d.Month, 1, 0, 0, 0, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    private static string PName(DateTime d) => $"p_{d.Year:D4}{d.Month:D2}";

    public async Task EnsureAsync(CancellationToken ct = default)
    {
        try
        {
            await using var c = await _f.OpenAsync(ct);
            foreach (var (table, col) in Tables)
            {
                await EnsureArchiveAsync(c, table);
                if (!await IsPartitionedAsync(c, table))
                    await InitialPartitionAsync(c, table, col);
                await EnsureFutureMonthsAsync(c, table, col);
            }
            _log.LogInformation("月分区维护完成：{Tables}", string.Join(", ", Tables.Select(t => t.Table)));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "月分区维护失败（不影响服务启动）");
        }
    }

    private static async Task<bool> IsPartitionedAsync(MySqlConnection c, string table) =>
        await c.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM information_schema.PARTITIONS " +
            "WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@t AND PARTITION_NAME IS NOT NULL",
            new { t = table }) > 0;

    /// <summary>归档表：结构同主表但不分区（CREATE LIKE 后去分区）。</summary>
    private async Task EnsureArchiveAsync(MySqlConnection c, string table)
    {
        var arc = table + "_archive";
        await c.ExecuteAsync($"CREATE TABLE IF NOT EXISTS `{arc}` LIKE `{table}`");
        if (await IsPartitionedAsync(c, arc))
            await c.ExecuteAsync($"ALTER TABLE `{arc}` REMOVE PARTITIONING");
    }

    private async Task InitialPartitionAsync(MySqlConnection c, string table, string col)
    {
        // 主键含分区列（id 保持首列以兼容 AUTO_INCREMENT；与现有唯一键不冲突）
        await c.ExecuteAsync($"ALTER TABLE `{table}` DROP PRIMARY KEY, ADD PRIMARY KEY (id, `{col}`)");

        var end = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(FutureMonths);
        var cur = new DateTime(StartYear, StartMonth, 1, 0, 0, 0, DateTimeKind.Utc);
        var parts = new List<string>();
        while (cur < end)
        {
            var nxt = cur.AddMonths(1);
            parts.Add($"PARTITION {PName(cur)} VALUES LESS THAN ({MonthStartMs(nxt)})");
            cur = nxt;
        }
        parts.Add("PARTITION p_max VALUES LESS THAN MAXVALUE");
        await c.ExecuteAsync($"ALTER TABLE `{table}` PARTITION BY RANGE (`{col}`) (\n{string.Join(",\n", parts)}\n)");
        _log.LogInformation("已按月分区 {Table}：{N} 个分区", table, parts.Count);
    }

    /// <summary>补齐到 当前月+FutureMonths（REORGANIZE p_max 拆出新月份分区）。</summary>
    private async Task EnsureFutureMonthsAsync(MySqlConnection c, string table, string col)
    {
        var existing = (await c.QueryAsync<string>(
            "SELECT PARTITION_NAME FROM information_schema.PARTITIONS " +
            "WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@t AND PARTITION_NAME IS NOT NULL",
            new { t = table })).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains("p_max")) return;

        var end = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(FutureMonths);
        var cur = new DateTime(StartYear, StartMonth, 1, 0, 0, 0, DateTimeKind.Utc);
        var add = new List<string>();
        while (cur < end)
        {
            if (!existing.Contains(PName(cur)))
                add.Add($"PARTITION {PName(cur)} VALUES LESS THAN ({MonthStartMs(cur.AddMonths(1))})");
            cur = cur.AddMonths(1);
        }
        if (add.Count == 0) return;
        add.Add("PARTITION p_max VALUES LESS THAN MAXVALUE");
        await c.ExecuteAsync($"ALTER TABLE `{table}` REORGANIZE PARTITION p_max INTO (\n{string.Join(",\n", add)}\n)");
        _log.LogInformation("补充月分区 {Table}：+{N} 个", table, add.Count - 1);
    }

    /// <summary>留存：把早于 (当前月 - months) 的分区归档到 *_archive 后 DROP。months&lt;=0 不处理（默认保留全部）。</summary>
    public async Task ApplyRetentionAsync(int months)
    {
        if (months <= 0) return;
        try
        {
            await using var c = await _f.OpenAsync();
            var cutoff = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(-months);
            foreach (var (table, _) in Tables)
            {
                if (!await IsPartitionedAsync(c, table)) continue;
                var parts = (await c.QueryAsync<string>(
                    "SELECT PARTITION_NAME FROM information_schema.PARTITIONS " +
                    "WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=@t AND PARTITION_NAME IS NOT NULL AND PARTITION_NAME<>'p_max'",
                    new { t = table })).ToList();
                foreach (var p in parts)
                {
                    if (p.Length != 8 || !p.StartsWith("p_")) continue;
                    if (!int.TryParse(p.AsSpan(2, 4), out var y) || !int.TryParse(p.AsSpan(6, 2), out var m)) continue;
                    if (new DateTime(y, m, 1, 0, 0, 0, DateTimeKind.Utc) >= cutoff) continue;
                    await c.ExecuteAsync($"INSERT INTO `{table}_archive` SELECT * FROM `{table}` PARTITION (`{p}`)");
                    await c.ExecuteAsync($"ALTER TABLE `{table}` DROP PARTITION `{p}`");
                    _log.LogInformation("归档并清理旧分区 {Table}.{P}", table, p);
                }
            }
        }
        catch (Exception ex) { _log.LogWarning(ex, "分区留存归档失败"); }
    }
}
