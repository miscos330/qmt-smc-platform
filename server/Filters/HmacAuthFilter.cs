using System.IO;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using XbyFund.Core.Contracts;
using XbyFund.Core.Options;
using XbyFund.Core.Security;

namespace XbyFund.Web.Filters;

/// <summary>
/// 客户端 API 签名校验：X-Client-Id / X-Timestamp / X-Nonce / X-Signature。
/// 安全不变量：
///  1) 限制请求体上限 (MaxClientBodyBytes)，防大包缓冲 OOM；
///  2) 规范路径包含 QueryString，防 GET 查询参数篡改；
///  3) 先校验 HMAC 签名，再向有界 NonceCache 登记 nonce，防未鉴权 nonce 泛洪/抢烧。
/// </summary>
public sealed class HmacAuthFilter : IAsyncActionFilter
{
    public const string ClientIdItemKey = "client_id";

    private readonly ClientSecretStore _secrets;
    private readonly NonceCache _nonces;
    private readonly ServerOptions _opt;

    public HmacAuthFilter(ClientSecretStore secrets, NonceCache nonces, IOptions<ServerOptions> opt)
    {
        _secrets = secrets; _nonces = nonces; _opt = opt.Value;
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var req = context.HttpContext.Request;
        var path = req.Path.Value ?? "";
        var maxBytes = _opt.MaxClientBodyBytes > 0 ? _opt.MaxClientBodyBytes : 4L * 1024 * 1024;

        if (req.ContentLength is > 0 && req.ContentLength.Value > maxBytes)
        {
            context.Result = Status(413, "请求体超出大小上限");
            return;
        }

        // register 豁免（body 内含 account + trading_password 自鉴权）
        if (path.EndsWith("/client/register", StringComparison.OrdinalIgnoreCase))
        {
            await next();
            return;
        }

        var clientId = req.Headers["X-Client-Id"].ToString();
        var ts = req.Headers["X-Timestamp"].ToString();
        var nonce = req.Headers["X-Nonce"].ToString();
        var sig = req.Headers["X-Signature"].ToString();

        if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(ts) ||
            string.IsNullOrEmpty(nonce) || string.IsNullOrEmpty(sig))
        {
            context.Result = Status(401, "缺少签名头");
            return;
        }

        if (!_secrets.TryGet(clientId, out var key))
        {
            context.Result = Status(401, "未注册或需重新注册");
            return;
        }

        if (!long.TryParse(ts, out var tsMs))
        {
            context.Result = Status(403, "时间戳非法");
            return;
        }
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (Math.Abs(nowMs - tsMs) > _opt.SignatureSkewSec * 1000L)
        {
            context.Result = Status(403, "时间戳超出允许时差");
            return;
        }

        // 有界读取原始 body（供模型绑定复读）
        req.EnableBuffering();
        req.Body.Position = 0;
        var (tooLarge, body) = await ReadBoundedUtf8Async(req.Body, maxBytes, context.HttpContext.RequestAborted);
        req.Body.Position = 0;
        if (tooLarge)
        {
            context.Result = Status(413, "请求体超出大小上限");
            return;
        }

        // 将 QueryString 纳入签名路径，防止 GET 参数篡改
        var signedPath = req.QueryString.HasValue ? path + req.QueryString.Value : path;
        if (!HmacAuthenticator.VerifySignature(key, req.Method, signedPath, ts, nonce, body, sig))
        {
            context.Result = Status(403, "签名校验失败");
            return;
        }

        // 仅在 HMAC 验签通过后再登记 nonce（含 clientId 命名空间隔离）
        var scopedNonce = $"{clientId}:{nonce}";
        if (!_nonces.TryRegister(scopedNonce, nowMs, _opt.SignatureSkewSec * 1000L))
        {
            context.Result = Status(403, "nonce 重放或缓存已满");
            return;
        }

        context.HttpContext.Items[ClientIdItemKey] = clientId;
        await next();
    }

    private static async Task<(bool TooLarge, string Body)> ReadBoundedUtf8Async(Stream stream, long maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        long total = 0;
        while (true)
        {
            var n = await stream.ReadAsync(buf, ct);
            if (n <= 0) break;
            total += n;
            if (total > maxBytes) return (true, "");
            ms.Write(buf, 0, n);
        }
        return (false, Encoding.UTF8.GetString(ms.ToArray()));
    }

    private static IActionResult Status(int code, string msg) =>
        new ObjectResult(ApiEnvelope<object>.Fail(code, msg)) { StatusCode = code };
}
