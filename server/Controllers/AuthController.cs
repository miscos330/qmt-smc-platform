using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using XbyFund.Core.Security;
using XbyFund.Data.Repositories;
using XbyFund.Data.Services;

namespace XbyFund.Web.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    public sealed class LoginDto { public string Username { get; set; } = ""; public string Password { get; set; } = ""; }

    private readonly UserService _users;
    private readonly AuditRepository _audit;
    private readonly LoginThrottle _throttle;

    public AuthController(UserService users, AuditRepository audit, LoginThrottle throttle)
    {
        _users = users;
        _audit = audit;
        _throttle = throttle;
    }

    [HttpPost("login")]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login([FromBody] LoginDto dto)
    {
        var username = (dto?.Username ?? "").Trim();
        var password = dto?.Password ?? "";
        var ip = Ip();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (_throttle.IsLocked(ip, username, now))
            return StatusCode(429, new { ok = false, msg = "登录失败次数过多，请稍后再试" });

        var u = await _users.ValidateWebLoginAsync(username, password);
        if (u is null)
        {
            _throttle.RecordFailure(ip, username, now);
            await _audit.LogAsync(null, null, "login_fail",
                System.Text.Json.JsonSerializer.Serialize(new { username }), ip);
            return Unauthorized(new { ok = false, msg = "用户名或密码错误" });
        }
        _throttle.Clear(ip, username);

        var csrfToken = CsrfGuard.GenerateToken();
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, u.Username),
            new(ClaimTypes.Role, u.Role),
            new("uid", u.Id.ToString()),
            new("account", u.Account ?? ""),
            new(CsrfGuard.ClaimType, csrfToken)
        };
        var id = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(id));
        await _audit.LogAsync(u.Id, null, "login", null, ip);
        return Ok(new { ok = true, role = u.Role, username = u.Username, csrf_token = csrfToken });
    }

    [HttpPost("logout")]
    [Authorize(Policy = "AnyUser")]
    public async Task<IActionResult> Logout()
    {
        var uid = long.TryParse(User.FindFirstValue("uid"), out var v) ? v : (long?)null;
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await _audit.LogAsync(uid, null, "logout", null, Ip());
        return Ok(new { ok = true });
    }

    [HttpGet("me")]
    [Authorize(Policy = "AnyUser")]
    public IActionResult Me() => Ok(new
    {
        ok = true,
        username = User.Identity?.Name,
        role = User.IsInRole("admin") ? "admin"
             : User.IsInRole("operator") ? "operator"
             : User.IsInRole("advisor") ? "advisor"
             : "customer",
        account = User.FindFirstValue("account"),
        csrf_token = User.FindFirstValue(CsrfGuard.ClaimType) ?? ""
    });

    private string? Ip() => HttpContext.Connection.RemoteIpAddress?.ToString();
}
