namespace XbyFund.Core.Security;

/// <summary>BCrypt 加盐口令哈希（Web 登录密码 + 交易密码均用，绝不存明文）。</summary>
public static class PasswordHasher
{
    public static string Hash(string password) =>
        BCrypt.Net.BCrypt.HashPassword(password, workFactor: 11);

    public static bool Verify(string password, string? hash) =>
        !string.IsNullOrEmpty(hash) && BCrypt.Net.BCrypt.Verify(password, hash);
}
