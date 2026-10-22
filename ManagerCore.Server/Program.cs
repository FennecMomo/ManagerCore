using ManagerCore.Server.Accounts;
using ManagerCore.Server.AgentPublishing;
using ManagerCore.Server.Distribution;
using ManagerCore.Server.Feedback;
using ManagerCore.Server.Platform;
using ManagerCore.Server.Software;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

if (args.Contains("--version")) { Console.WriteLine(ServerVersion.Current); return; }
if (args.Contains("--help"))
{
    Console.WriteLine("ManagerCore.Server [reset-password --username USER] [--data-dir PATH] [--listen-address IP] [--port PORT] [--http-port PORT|0]\n默认端口 5088；环境变量 ManagerCore__DataDirectory / ListenAddress / Port。重置密码时先停止服务，密码通过提示输入。"); return;
}
var reset = args.FirstOrDefault() == "reset-password";
string? resetUsername = null;
var configurationOverrides = new Dictionary<string, string?>();
var frameworkArgs = new List<string>();
for (var index = reset ? 1 : 0; index < args.Length; index++)
{
    var key = args[index];
    if (key is "--data-dir" or "--listen-address" or "--port" or "--http-port" or "--username")
    {
        if (++index >= args.Length) throw new ArgumentException("参数缺少值：" + key);
        if (key == "--username") resetUsername = args[index];
        else configurationOverrides["ManagerCore:" + (key == "--data-dir" ? "DataDirectory" : key == "--port" ? "Port" : key == "--http-port" ? "HttpPort" : "ListenAddress")] = args[index];
    }
    else frameworkArgs.Add(key);
}
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = frameworkArgs.ToArray(), ContentRootPath = AppContext.BaseDirectory });
builder.Configuration.AddInMemoryCollection(configurationOverrides);
var hostOptions = ServerOptions.Load(builder.Configuration);
var listenHost = hostOptions.ListenAddress.Contains(':') ? $"[{hostOptions.ListenAddress}]" : hostOptions.ListenAddress;
var urls = new List<string> { $"http://{listenHost}:{hostOptions.Port}" };
if (hostOptions.HttpPort is { } httpPort) urls.Add($"http://{listenHost}:{httpPort}");
builder.WebHost.UseUrls(urls.ToArray());
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = FeedbackRules.MaxRequestBytes);
builder.Logging.ClearProviders(); builder.Logging.AddJsonConsole();
builder.Services.AddWindowsService(options => options.ServiceName = "ManagerCore");
builder.Services.AddSingleton(services => ServerOptions.Load(services.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton<DataDirectoryLease>();
builder.Services.AddDbContext<PlatformDbContext>((services, options) => options.UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(services.GetRequiredService<ServerOptions>().DataDirectory, "managercore.db"), ForeignKeys = true, DefaultTimeout = 15 }.ToString()));
builder.Services.AddDataProtection().SetApplicationName("ManagerCore");
builder.Services.AddOptions<KeyManagementOptions>().Configure<ServerOptions, ILoggerFactory>((options, config, logs) =>
{
    var directory = new DirectoryInfo(Path.Combine(config.DataDirectory, "keys")); directory.Create();
    options.XmlRepository = new FileSystemXmlRepository(directory, logs);
    if (OperatingSystem.IsWindows()) options.XmlEncryptor = new Microsoft.AspNetCore.DataProtection.XmlEncryption.DpapiXmlEncryptor(true, logs);
});
builder.Services.AddIdentity<IdentityUser, IdentityRole>(options =>
{
    options.Password.RequiredLength = 1; options.Password.RequireDigit = false; options.Password.RequireLowercase = false; options.Password.RequireUppercase = false; options.Password.RequireNonAlphanumeric = false;
    options.Password.RequiredUniqueChars = 1;
    options.Lockout.AllowedForNewUsers = false;
    options.SignIn.RequireConfirmedAccount = false;
}).AddEntityFrameworkStores<PlatformDbContext>().AddDefaultTokenProviders();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "ManagerCore.Session"; options.Cookie.HttpOnly = true; options.Cookie.SameSite = SameSiteMode.Strict; options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.ExpireTimeSpan = TimeSpan.FromDays(30); options.SlidingExpiration = true;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery(options => { options.HeaderName = "X-CSRF-Token"; options.Cookie.Name = "ManagerCore.Csrf"; options.Cookie.SameSite = SameSiteMode.Strict; });
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.OnRejected = async (context, token) => { context.HttpContext.Response.Headers.RetryAfter = "60"; await Api.Error(429, "请求过于频繁，请稍后重试。").ExecuteAsync(context.HttpContext); };
    options.AddPolicy("feedback", context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit = context.RequestServices.GetRequiredService<ServerOptions>().IpRequestsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.AddPolicy("account", context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
});
builder.Services.AddSingleton<FeedbackRegistration>();
builder.Services.AddAgentPublishing();
builder.Services.AddFeedbackModule().AddDistributionModule();
var app = builder.Build();
_ = app.Services.GetRequiredService<DataDirectoryLease>();
using (var scope = app.Services.CreateScope())
{
    var options = scope.ServiceProvider.GetRequiredService<ServerOptions>(); Directory.CreateDirectory(options.DataDirectory);
    var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
    await db.Database.MigrateAsync();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
    // Clear lockouts created by earlier releases when upgrading an existing database.
    await db.Users.Where(user => user.LockoutEnabled || user.LockoutEnd != null || user.AccessFailedCount != 0)
        .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.LockoutEnabled, false)
            .SetProperty(user => user.LockoutEnd, (DateTimeOffset?)null).SetProperty(user => user.AccessFailedCount, 0));
    if (reset)
    {
        if (string.IsNullOrWhiteSpace(resetUsername)) { Console.Error.WriteLine("需要 --username USER。"); Environment.ExitCode = 2; return; }
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>(); var user = await users.FindByNameAsync(resetUsername);
        if (user is null) { Console.Error.WriteLine("账号不存在。"); Environment.ExitCode = 2; return; }
        Console.Write("新密码："); var password = ReadSecret(); Console.Write("确认密码："); var confirmation = ReadSecret();
        if (password != confirmation || password.Length is < 1 or > 128) { Console.Error.WriteLine("密码不一致、为空或超过 128 字符。"); Environment.ExitCode = 2; return; }
        var result = await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), password);
        Console.WriteLine(result.Succeeded ? "密码已重置，已有会话已失效。" : "密码不能为空，最多 128 字符。"); Environment.ExitCode = result.Succeeded ? 0 : 2; return;
    }
    var storage = scope.ServiceProvider.GetRequiredService<AttachmentStorage>(); storage.Initialize(); await storage.RecoverAsync(db);
    await scope.ServiceProvider.GetRequiredService<PackageStorage>().RecoverAsync(db);
}
app.Use(async (http, next) =>
{
    http.Response.Headers.XContentTypeOptions = "nosniff";
    http.Response.Headers["Referrer-Policy"] = "no-referrer";
    http.Response.Headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; script-src 'self'; style-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    if (http.Request.Path.StartsWithSegments("/api")) http.Response.Headers.CacheControl = "no-store";
    try { await next(); }
    catch (FeedbackException ex) when (!http.Response.HasStarted) { await Api.Error(ex.Status, ex.Message).ExecuteAsync(http); }
    catch (DbUpdateConcurrencyException) when (!http.Response.HasStarted) { await Api.Error(409, "反馈已被更新，请刷新后重试。").ExecuteAsync(http); }
    catch (BadHttpRequestException ex) when (!http.Response.HasStarted) { await Api.Error(ex.StatusCode, "请求格式或大小无效。").ExecuteAsync(http); }
    catch (IOException ex) when (!http.Response.HasStarted && !http.RequestAborted.IsCancellationRequested) { app.Logger.LogError(ex, "存储操作失败。"); await Api.Error(507, "存储暂时不可用。").ExecuteAsync(http); }
    catch (UnauthorizedAccessException ex) when (!http.Response.HasStarted) { app.Logger.LogError(ex, "存储权限不足。"); await Api.Error(507, "存储权限不足。").ExecuteAsync(http); }
    catch (Microsoft.Data.Sqlite.SqliteException ex) when (!http.Response.HasStarted && ex.SqliteErrorCode is 3 or 8 or 10 or 13 or 14) { app.Logger.LogError(ex, "数据库存储不可用。"); await Api.Error(507, "数据库存储暂时不可用。").ExecuteAsync(http); }
    catch (DbUpdateException ex) when (!http.Response.HasStarted && ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 3 or 8 or 10 or 13 or 14 }) { app.Logger.LogError(ex, "数据库存储不可用。"); await Api.Error(507, "数据库存储暂时不可用。").ExecuteAsync(http); }
});
app.UseDefaultFiles(); app.UseStaticFiles(); app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter();
app.MapAgentPublishing(); app.MapAccounts(); app.MapSoftware(); app.MapFeedbackModule(); app.MapDistributionModule();
app.MapGet("/api/v1/capabilities", () => Results.Ok(new { name = "ManagerCore", version = ServerVersion.Current, software = true, feedback = true, distribution = DistributionModule.Enabled, agentPublishing = true, feedbackRules = new { maxAttachments = 10, maxImageBytes = 10L * 1024 * 1024, maxOtherBytes = 25L * 1024 * 1024, maxTotalBytes = FeedbackRules.MaxTotalBytes, extensions = FeedbackRules.Images.Concat(FeedbackRules.Others).Order() } }));
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (PlatformDbContext db) => await db.Database.CanConnectAsync() ? Results.Ok(new { status = "ready", version = ServerVersion.Current }) : Results.StatusCode(503));
await app.RunAsync();

static string ReadSecret()
{
    if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
    var value = new System.Text.StringBuilder();
    while (true) { var key = Console.ReadKey(true); if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return value.ToString(); } if (key.Key == ConsoleKey.Backspace) { if (value.Length > 0) value.Length--; } else if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar); }
}
public partial class Program { }
