using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using System.Windows;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using XbyFund.Core.Options;
using XbyFund.Core.Security;
using XbyFund.Data;
using XbyFund.Data.Repositories;
using XbyFund.Data.Services;
using XbyFund.Web.Hubs;

namespace XbyFund.Wpf;

/// <summary>
/// 单 EXE 入口：启动后在进程内开 Kestrel（客户端 API + 浏览器看盘静态页），
/// 同时弹出 WPF 运维管理窗口。两者共用同一套 DI / 服务 / MySQL。
/// </summary>
public partial class App : Application
{
    private WebApplication? _web;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            DapperConfig.Configure();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory
            });
            builder.Services.Configure<ServerOptions>(builder.Configuration.GetSection(ServerOptions.SectionName));
            var opt = builder.Configuration.GetSection(ServerOptions.SectionName).Get<ServerOptions>() ?? new ServerOptions();
            builder.WebHost.UseUrls($"http://{opt.ApiBindAddress}:{opt.ApiPort}");

            // 共享服务（单例：供 HTTP 控制器与 WPF VM 共用）
            builder.Services.AddSingleton<MySqlConnectionFactory>();
            builder.Services.AddSingleton<NonceCache>();
            builder.Services.AddSingleton<LoginThrottle>();
            builder.Services.AddSingleton<ClientSecretStore>();
            builder.Services.AddSingleton<RiskComplianceTracker>();
            builder.Services.AddSingleton<TradingCalendarService>();
            builder.Services.AddSingleton<AnnouncementRiskService>();
            builder.Services.AddSingleton<PickOutcomeEvaluator>();
            builder.Services.AddSingleton<MarketSentimentService>();
            builder.Services.AddSingleton<UserRepository>();
            builder.Services.AddSingleton<ClientRepository>();
            builder.Services.AddSingleton<CommandRepository>();
            builder.Services.AddSingleton<PlanRepository>();
            builder.Services.AddSingleton<IngestRepository>();
            builder.Services.AddSingleton<AuditRepository>();
            builder.Services.AddSingleton<ReadRepository>();
            builder.Services.AddSingleton<AnnouncementRepository>();
            builder.Services.AddSingleton<StockPickRepository>();
            builder.Services.AddSingleton<PoolChangeLogRepository>();
            builder.Services.AddSingleton<ConnectionEventRepository>();
            builder.Services.AddSingleton<BacktestRepository>();
            builder.Services.AddSingleton<SectorRepository>();
            builder.Services.AddSingleton<OperatorRepository>();
            builder.Services.AddSingleton<AdvisorRepository>();
            builder.Services.AddSingleton<JobScheduler>();
            builder.Services.AddSingleton<ReportSummaryCache>();
            builder.Services.AddSingleton<ConfigService>();
            builder.Services.AddSingleton<SymbolResolver>();
            builder.Services.AddSingleton<DeepSeekService>();
            builder.Services.AddSingleton<PoolValidationService>();
            builder.Services.AddSingleton<PoolUpdateOrchestrator>();
            builder.Services.AddSingleton<ClientService>();
            builder.Services.AddSingleton<UserService>();
            builder.Services.AddSingleton<DatabaseInitializer>();
            builder.Services.AddSingleton<PartitionService>();
            builder.Services.AddSingleton<XbyFund.Data.Services.BackupService>();
            builder.Services.AddSingleton<SettingsRepository>();
            builder.Services.AddSingleton<ServerSettings>();
            builder.Services.AddMemoryCache();
            builder.Services.AddSignalR();
            builder.Services.AddSingleton<TerminalBroadcaster>();
            builder.Services.AddSingleton<MarketBarsService>();
            builder.Services.AddSingleton<AlertWebhookService>();
            builder.Services.AddScoped<XbyFund.Web.Filters.HmacAuthFilter>();

            builder.Services.AddRateLimiter(rl =>
            {
                rl.RejectionStatusCode = 429;
                rl.OnRejected = async (ctx, ct) =>
                {
                    ctx.HttpContext.Response.ContentType = "application/json; charset=utf-8";
                    await ctx.HttpContext.Response.WriteAsJsonAsync(
                        new { ok = false, code = 429, msg = "请求过于频繁，请稍后再试" }, ct);
                };
                static string IpKey(HttpContext c) => c.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                rl.AddPolicy("auth", c => RateLimitPartition.GetFixedWindowLimiter(IpKey(c),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
                rl.AddPolicy("client", c => RateLimitPartition.GetFixedWindowLimiter(IpKey(c),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
                rl.AddPolicy("web", c => RateLimitPartition.GetFixedWindowLimiter(IpKey(c),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 240, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            });

            builder.Services.AddControllers();
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(o =>
                {
                    o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
                    o.SlidingExpiration = true;
                    o.Cookie.HttpOnly = true;
                    o.Cookie.SameSite = SameSiteMode.Strict;
                    o.Cookie.SecurePolicy = opt.AllowInsecureCookies
                        ? CookieSecurePolicy.SameAsRequest
                        : CookieSecurePolicy.Always;
                    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
                });
            builder.Services.AddAuthorization(o =>
            {
                o.AddPolicy("AdminOnly", p => p.RequireRole("admin"));
                o.AddPolicy("OperatorOnly", p => p.RequireRole("operator"));
                o.AddPolicy("AdvisorOnly", p => p.RequireRole("advisor"));
                o.AddPolicy("AnyUser", p => p.RequireAuthenticatedUser());
            });

            builder.Services.AddSingleton<MainViewModel>();

            builder.Services.AddHostedService<ClientConnectionMonitor>();
            builder.Services.AddHostedService<XbyFund.Data.Services.AutoBackupService>();
            builder.Services.AddHostedService<XbyFund.Data.Services.PoolUpdateService>();

            var app = builder.Build();

            await app.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync();
            await app.Services.GetRequiredService<PartitionService>().EnsureAsync();
            await app.Services.GetRequiredService<ServerSettings>().LoadAsync();

            // 严格受信任反向代理白名单（默认仅回环地址，防止伪造 X-Forwarded-For 绕过本机校验）
            var fwd = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor
                                 | ForwardedHeaders.XForwardedProto
                                 | ForwardedHeaders.XForwardedHost,
                ForwardLimit = 2
            };
            fwd.KnownIPNetworks.Clear();
            fwd.KnownProxies.Clear();
            foreach (var raw in opt.TrustedProxies ?? new[] { "127.0.0.1", "::1" })
            {
                var entry = (raw ?? "").Trim();
                if (string.IsNullOrEmpty(entry)) continue;
                if (entry.Contains('/') && System.Net.IPNetwork.TryParse(entry, out var net))
                    fwd.KnownIPNetworks.Add(net);
                else if (IPAddress.TryParse(entry, out var ip))
                    fwd.KnownProxies.Add(ip);
            }
            app.UseForwardedHeaders(fwd);

            // 基础安全响应头
            app.Use(async (ctx, next) =>
            {
                ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
                ctx.Response.Headers["X-Frame-Options"] = "DENY";
                ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
                await next();
            });

            // 兼容旧版多页 *.html 书签（重定向至新 SPA Hash 路由，同时兼容根路径与反代子路径）
            app.Use(async (ctx, next) =>
            {
                var p = ctx.Request.Path.Value ?? "";
                var target = p.ToLowerInvariant() switch
                {
                    "/login.html" => "./#/login",
                    "/admin.html" => "./#/admin",
                    "/dashboard.html" => "./#/dashboard",
                    "/advisor.html" => "./#/advisor",
                    "/operator.html" => "./#/operator",
                    _ => null
                };
                if (target is not null)
                {
                    ctx.Response.Redirect(target + ctx.Request.QueryString.Value, permanent: false);
                    return;
                }
                await next();
            });

            app.UseDefaultFiles();
            app.UseStaticFiles();
            app.UseRouting();
            app.UseRateLimiter();

            // 防 CC 闸门：客户端 API 必带正确 X-Access-Key（先于 HMAC/账户校验）
            var settings = app.Services.GetRequiredService<ServerSettings>();
            app.Use(async (ctx, next) =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api/v1/client"))
                {
                    var provided = ctx.Request.Headers["X-Access-Key"].ToString();
                    var expected = settings.AccessKey;
                    var ok = !string.IsNullOrEmpty(expected) &&
                             System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                                 System.Text.Encoding.UTF8.GetBytes(provided ?? ""),
                                 System.Text.Encoding.UTF8.GetBytes(expected));
                    if (!ok)
                    {
                        ctx.Response.StatusCode = 401;
                        await ctx.Response.WriteAsJsonAsync(new { ok = false, code = 401, msg = "invalid access key" });
                        return;
                    }
                    ctx.Request.EnableBuffering();
                }
                await next();
            });

            app.UseAuthentication();

            // 纯内存 CSRF 令牌校验：保护所有已登录用户的变更型 Web API 请求
            app.Use(async (ctx, next) =>
            {
                if (ctx.User?.Identity?.IsAuthenticated == true &&
                    CsrfGuard.RequiresValidation(ctx.Request.Method, ctx.Request.Path.Value ?? ""))
                {
                    var expected = ctx.User.FindFirstValue(CsrfGuard.ClaimType);
                    var provided = ctx.Request.Headers[CsrfGuard.HeaderName].ToString();
                    if (!CsrfGuard.Validate(expected, provided))
                    {
                        ctx.Response.StatusCode = 403;
                        await ctx.Response.WriteAsJsonAsync(new { ok = false, code = 403, msg = "csrf_token_invalid" });
                        return;
                    }
                }
                await next();
            });

            app.UseAuthorization();
            app.MapControllers();
            app.MapHub<TerminalHub>("/hubs/terminal");

            // SPA 客户端路由回退：仅拦截非 /api、非 /hubs、无文件扩展名的 GET 请求
            app.MapFallback(async ctx =>
            {
                var path = ctx.Request.Path.Value ?? "";
                if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/hubs/", StringComparison.OrdinalIgnoreCase) ||
                    System.IO.Path.HasExtension(path))
                {
                    ctx.Response.StatusCode = 404;
                    return;
                }
                var indexFile = System.IO.Path.Combine(app.Environment.WebRootPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "wwwroot"), "index.html");
                if (!System.IO.File.Exists(indexFile))
                {
                    ctx.Response.StatusCode = 404;
                    return;
                }
                ctx.Response.ContentType = "text/html; charset=utf-8";
                await ctx.Response.SendFileAsync(indexFile);
            });

            await app.StartAsync();
            _web = app;

            var vm = app.Services.GetRequiredService<MainViewModel>();
            new MainWindow(vm).Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("启动失败：" + ex, "QMT-SMC Server", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _web?.StopAsync().GetAwaiter().GetResult(); }
        catch { /* ignore */ }
        base.OnExit(e);
    }
}
