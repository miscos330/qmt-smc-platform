using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.Options;
using MySqlConnector;
using XbyFund.Core.Options;

namespace XbyFund.Data.Services;

/// <summary>
/// 数据库备份/恢复共享逻辑（mysqldump 导出 / mysql 恢复）。
/// 密码走 MYSQL_PWD 环境变量，不进命令行；stdout/stderr 并发排空避免管道死锁。
/// </summary>
public sealed class BackupService
{
    private readonly ServerOptions _opt;
    public BackupService(IOptions<ServerOptions> opt) => _opt = opt.Value;

    public static string FindTool(string exe)
    {
        foreach (var root in new[] { @"C:\Program Files\MySQL", @"C:\Program Files (x86)\MySQL" })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var p = Path.Combine(dir, "bin", exe);
                if (File.Exists(p)) return p;
            }
        }
        return exe;
    }

    private (string host, uint port, string user, string pwd, string db) Conn()
    {
        var csb = new MySqlConnectionStringBuilder(_opt.MySqlConnectionString);
        return (csb.Server, csb.Port, csb.UserID, csb.Password, _opt.DatabaseName);
    }

    /// <summary>导出整库到指定 .sql 文件。成功返回 null，失败返回错误信息。</summary>
    public async Task<string?> ExportToFileAsync(string filePath, CancellationToken ct = default)
    {
        var (host, port, user, pwd, db) = Conn();
        var psi = new ProcessStartInfo
        {
            FileName = FindTool("mysqldump.exe"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["MYSQL_PWD"] = pwd;
        foreach (var a in new[] { $"--host={host}", $"--port={port}", $"--user={user}",
                                  "--single-transaction", "--routines", "--events",
                                  "--default-character-set=utf8mb4", "--add-drop-table", db })
            psi.ArgumentList.Add(a);
        try
        {
            using var proc = Process.Start(psi)!;
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            await using (var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var outTask = proc.StandardOutput.BaseStream.CopyToAsync(fs, ct);
                await Task.WhenAll(outTask, errTask);
            }
            var err = await errTask;
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0)
            {
                if (File.Exists(filePath)) File.Delete(filePath);
                return string.IsNullOrWhiteSpace(err) ? "mysqldump 错误" : err.Trim();
            }
            return null;
        }
        catch (Exception ex)
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            return "mysqldump 未找到或无法执行：" + ex.Message;
        }
    }

    /// <summary>用 .sql 文件恢复整库。成功返回 null，失败返回错误信息。</summary>
    public async Task<string?> RestoreFromFileAsync(string filePath, CancellationToken ct = default)
    {
        var (host, port, user, pwd, db) = Conn();
        var psi = new ProcessStartInfo
        {
            FileName = FindTool("mysql.exe"),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["MYSQL_PWD"] = pwd;
        foreach (var a in new[] { $"--host={host}", $"--port={port}", $"--user={user}",
                                  "--batch", "--default-character-set=utf8mb4", db })
            psi.ArgumentList.Add(a);
        try
        {
            using var proc = Process.Start(psi)!;
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            var inTask = Task.Run(async () =>
            {
                await using var fin = File.OpenRead(filePath);
                await fin.CopyToAsync(proc.StandardInput.BaseStream, ct);
                proc.StandardInput.Close();
            }, ct);
            await Task.WhenAll(inTask, outTask, errTask);
            var err = await errTask;
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0)
                return string.IsNullOrWhiteSpace(err) ? "mysql 错误" : err.Trim();
            return null;
        }
        catch (Exception ex)
        {
            return "mysql 未找到或无法执行：" + ex.Message;
        }
    }
}
