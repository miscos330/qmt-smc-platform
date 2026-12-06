using System.IO;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using XbyFund.Data.Repositories;
using XbyFund.Data.Services;

namespace XbyFund.Web.Controllers;

/// <summary>
/// 数据库备份/恢复（仅管理员）：导出整库 SQL 下载、上传 SQL 恢复。
/// 使用唯一 Guid 临时文件名避免并发导出冲突，并记录审计日志。
/// </summary>
[ApiController]
[Route("api/web/backup")]
[Authorize(Policy = "AdminOnly")]
public sealed class BackupController : ControllerBase
{
    private readonly BackupService _backup;
    private readonly AuditRepository _audit;

    public BackupController(BackupService backup, AuditRepository audit)
    {
        _backup = backup;
        _audit = audit;
    }

    private long? Uid => long.TryParse(User.FindFirstValue("uid"), out var v) ? v : null;
    private string? Ip => HttpContext.Connection.RemoteIpAddress?.ToString();

    [HttpGet("export")]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var tmp = Path.Combine(Path.GetTempPath(), $"qmtsmc_backup_{stamp}_{Guid.NewGuid():N}.sql");
        var err = await _backup.ExportToFileAsync(tmp, ct);
        if (err != null) return StatusCode(500, new { ok = false, msg = "导出失败：" + err });
        await _audit.LogAsync(Uid, null, "backup_export", null, Ip);
        var stream = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.DeleteOnClose);
        return File(stream, "application/sql", $"qmtsmc_backup_{stamp}.sql");
    }

    [HttpPost("import")]
    [RequestSizeLimit(1024L * 1024 * 1024)] // 1GB
    public async Task<IActionResult> Import(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return BadRequest(new { ok = false, msg = "未上传文件" });
        if (!file.FileName.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { ok = false, msg = "仅允许上传 .sql 备份文件" });
        var tmp = Path.Combine(Path.GetTempPath(), $"qmtsmc_import_{Guid.NewGuid():N}.sql");
        await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            await file.CopyToAsync(fs, ct);
        try
        {
            var err = await _backup.RestoreFromFileAsync(tmp, ct);
            if (err != null) return StatusCode(500, new { ok = false, msg = "恢复失败：" + err });
            await _audit.LogAsync(Uid, null, "backup_import",
                System.Text.Json.JsonSerializer.Serialize(new { size = file.Length }), Ip);
            return Ok(new { ok = true, msg = "恢复完成（建议重启服务端以重新加载）" });
        }
        finally { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); }
    }
}
