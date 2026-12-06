using System.Security.Cryptography;
using System.Text;

namespace XbyFund.Core.Security;

/// <summary>
/// 请求签名（需求 §3.1）：客户端用由交易密码派生的 HMAC 密钥对请求签名，服务端校验。
/// 待签名串 = METHOD \n PATH \n X-Timestamp \n X-Nonce \n SHA256(body)。
/// 密钥派生：HKDF-SHA256(ikm=trading_password, salt=account, info="xbyfund-hmac-v1")。
/// </summary>
public static class HmacAuthenticator
{
    private static readonly byte[] Info = Encoding.UTF8.GetBytes("xbyfund-hmac-v1");

    /// <summary>由交易密码 + 账号派生 HMAC 密钥（客户端与服务端各自独立派生出相同密钥）。</summary>
    public static byte[] DeriveKey(string tradingPassword, string account)
    {
        var ikm = Encoding.UTF8.GetBytes(tradingPassword);
        var salt = Encoding.UTF8.GetBytes(account);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, outputLength: 32, salt: salt, info: Info);
    }

    public static string Sha256Base64(string body)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(body ?? ""));
        return Convert.ToBase64String(hash);
    }

    public static string ComputeSignature(byte[] key, string method, string path,
        string timestamp, string nonce, string body)
    {
        var canonical = $"{method}\n{path}\n{timestamp}\n{nonce}\n{Sha256Base64(body)}";
        using var hmac = new HMACSHA256(key);
        var sig = hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToBase64String(sig);
    }

    /// <summary>常量时间比较，防时序侧信道。</summary>
    public static bool VerifySignature(byte[] key, string method, string path,
        string timestamp, string nonce, string body, string providedSignature)
    {
        var expected = ComputeSignature(key, method, path, timestamp, nonce, body);
        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(providedSignature ?? "");
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
