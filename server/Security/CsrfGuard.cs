using System.Security.Cryptography;
using System.Text;

namespace XbyFund.Core.Security;

/// <summary>
/// 纯内存 CSRF 令牌校验：Token 写入加密认证 Cookie 的 Claim，前端通过 /api/auth/login 或 /api/auth/me
/// 读取后仅保存在 JS 模块内存中（严禁写入 localStorage），所有变更型 Web API 必须携带 X-CSRF-Token 头。
/// </summary>
public static class CsrfGuard
{
    public const string HeaderName = "X-CSRF-Token";
    public const string ClaimType = "csrf";

    public static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool Validate(string? expected, string? provided)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(provided))
            return false;
        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(provided);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    public static bool RequiresValidation(string method, string path)
    {
        if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrEmpty(path)) return false;

        // 客户端 API 走独立 HMAC + Nonce 签名
        if (path.StartsWith("/api/v1/client", StringComparison.OrdinalIgnoreCase))
            return false;

        // 登录前尚无会话；本机 notify 回调走独立 Bearer Token
        if (path.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/web/deepseek/job/notify", StringComparison.OrdinalIgnoreCase))
            return false;

        return path.StartsWith("/api/web/", StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith("/hubs/", StringComparison.OrdinalIgnoreCase) ||
               path.Equals("/api/auth/logout", StringComparison.OrdinalIgnoreCase);
    }
}
