using System.IO;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace XbyFund.Data.Services;

/// <summary>
/// 每 7 天自动导出一份整库 SQL 到本地 bak/ 目录作兜底。
/// 按天检查（重启不丢计划）：最新备份距今 ≥7 天（或无备份）就立即导出。备份文件全部保留（不自动清理）。
/// </summary>
public sealed class AutoBackupService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(7);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

    private readonly BackupService _backup;
    private readonly ILogger<AutoBackupService> _log;
    public AutoBackupService(BackupService backup, ILogger<AutoBackupService> log) { _backup = backup; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); } catch { return; }

        var dir = Path.Combine(AppContext.BaseDirectory, "bak");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var newest = new DirectoryInfo(dir).GetFiles("xbyfund_backup_*.sql")
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                var due = newest is null || (DateTime.UtcNow - newest.LastWriteTimeUtc) >= Interval;
                if (due)
                {
                    var path = Path.Combine(dir, $"xbyfund_backup_{DateTime.Now:yyyyMMdd_HHmmss}.sql");
                    var err = await _backup.ExportToFileAsync(path, stoppingToken);
                    if (err is null) _log.LogInformation("自动备份完成（7天兜底）：{Path}", path);
                    else _log.LogWarning("自动备份失败：{Err}", err);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _log.LogWarning(ex, "自动备份循环异常"); }

            try { await Task.Delay(CheckEvery, stoppingToken); } catch { break; }
        }
    }
}
