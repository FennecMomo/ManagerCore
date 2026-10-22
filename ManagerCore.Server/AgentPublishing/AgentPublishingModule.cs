using ManagerCore.Server.Distribution;
using ManagerCore.Server.Feedback;
using ManagerCore.Server.Platform;
using ManagerCore.Server.Software;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace ManagerCore.Server.AgentPublishing;

public sealed record AgentSoftwareInput(string SoftwareKey, string Name, string? Description, string? WebsiteUrl = null);

public static class AgentPublishingModule
{
    public const string ApiBase = "/api/v1/agent/publish";
    public static IServiceCollection AddAgentPublishing(this IServiceCollection services) => services.AddSingleton<AgentPublishSessions>();
    public static void MapAgentPublishing(this WebApplication app)
    {
        app.MapGet(AgentSkillAssets.ManifestPath, () => Results.Ok(new { items = new[] { new
        {
            name = AgentSkillAssets.Name, version = AgentSkillAssets.Version, serverVersion = ServerVersion.Current,
            skillPath = AgentSkillAssets.SkillPath, downloadPath = AgentSkillAssets.DownloadPath,
            sha256 = AgentSkillAssets.BundleSha256, fileHashes = AgentSkillAssets.FileHashes
        } } })).AllowAnonymous();
        app.MapGet(AgentSkillAssets.SkillPath, () => Results.File(AgentSkillAssets.Read("ManagerCore.AgentSkill.SKILL.md"), "text/markdown; charset=utf-8", "SKILL.md")).AllowAnonymous();
        app.MapGet(AgentSkillAssets.DownloadPath, () => Results.File(AgentSkillAssets.Bundle.Value, "application/zip", AgentSkillAssets.Name + ".zip")).AllowAnonymous();
        app.MapPost("/api/v1/browser/agent-publish/prompt", async (HttpContext http, PlatformDbContext db, AgentPublishSessions sessions) =>
        {
            var owner = await db.Users.AsNoTracking().SingleAsync(x => x.Id == http.User.OwnerId());
            var connectionToken = sessions.Create(owner);
            return Results.Ok(new { token = connectionToken, expiresUtc = (string?)null, skillName = AgentSkillAssets.Name, skillVersion = AgentSkillAssets.Version,
                manifestPath = (http.Request.PathBase.Value ?? "") + AgentSkillAssets.ManifestPath,
                skillPath = (http.Request.PathBase.Value ?? "") + AgentSkillAssets.SkillPath, downloadPath = (http.Request.PathBase.Value ?? "") + AgentSkillAssets.DownloadPath,
                apiBase = (http.Request.PathBase.Value ?? "") + ApiBase });
        }).RequireAuthorization();

        // Bearer capabilities only apply here. Browser cookies never substitute for the grant.
        var agent = app.MapGroup(ApiBase).AddEndpointFilter(async (context, next) =>
        {
            var sessions = context.HttpContext.RequestServices.GetRequiredService<AgentPublishSessions>();
            var db = context.HttpContext.RequestServices.GetRequiredService<PlatformDbContext>();
            var principal = await sessions.AuthenticateAsync(context.HttpContext, db);
            if (principal is null) return Api.Error(401, "Agent 连接资料无效，请检查本地 Skill 的连接配置。");
            context.HttpContext.User = principal;
            return await next(context);
        });
        DeltaApi.MapManagement(agent);
        agent.MapGet("/software", async (HttpContext http, PlatformDbContext db) => Results.Ok(new { items = await db.Software.AsNoTracking().Where(x => x.OwnerId == http.User.OwnerId()).OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Description, x.WebsiteUrl, x.SoftwareKey, x.IsListed }).ToArrayAsync() }));
        agent.MapPut("/software/{id:guid}/website", SoftwareModule.UpdateWebsiteAsync);
        // Keep JSON binding inside the handler so the Bearer filter runs before any body is read.
        agent.MapPost("/software", async (HttpContext http, PlatformDbContext db, FeedbackWriteGate gate, CancellationToken token) =>
        {
            if (!http.Request.HasJsonContentType()) return Api.Error(415, "请使用 JSON 登记软件。");
            if (http.Request.ContentLength > 32 * 1024) return Api.Error(413, "软件资料最多32 KiB。");
            var bytes = new byte[32 * 1024 + 1]; var count = 0;
            while (count < bytes.Length)
            {
                var read = await http.Request.Body.ReadAsync(bytes.AsMemory(count), token);
                if (read == 0) break;
                count += read;
            }
            if (count == bytes.Length) return Api.Error(413, "软件资料最多32 KiB。");
            AgentSoftwareInput? input;
            try { input = JsonSerializer.Deserialize<AgentSoftwareInput>(bytes.AsSpan(0, count), FeedbackRules.Json); }
            catch (JsonException) { return Api.Error(400, "软件 JSON 格式无效。"); }
            return input is null ? Api.Error(400, "请填写软件资料。") : await CreateSoftware(input, http, db, gate, token);
        });
        agent.MapGet("/software/{id:guid}/releases", async (Guid id, HttpContext http, PlatformDbContext db) =>
        {
            if (!await Owns(db, http, id)) return Results.NotFound();
            var items = await db.Releases.AsNoTracking().Where(x => x.SoftwareId == id).ToArrayAsync();
            return Results.Ok(new { items = items.OrderByDescending(x => Version.Parse(x.Version)).Select(DistributionModule.ReleaseView) });
        });
        agent.MapPost("/software/{id:guid}/links", async (Guid id, HttpContext http, PlatformDbContext db, CancellationToken token) =>
        {
            if (!await Owns(db, http, id)) return Results.NotFound();
            if (!http.Request.HasJsonContentType()) return Api.Error(415, "请使用 JSON 发布访问地址。");
            LinkReleaseInput? input;
            try { input = await http.Request.ReadFromJsonAsync<LinkReleaseInput>(token); }
            catch (JsonException) { return Api.Error(400, "访问地址 JSON 格式无效。"); }
            return input is null ? Api.Error(400, "请填写版本和访问地址。") : await LinkPublishing.PublishAsync(id, input, db, token);
        });
        agent.MapPost("/software/{id:guid}/releases", async (Guid id, HttpContext http, PlatformDbContext db, PackageStorage storage, CancellationToken token) =>
        {
            if (!await Owns(db, http, id)) return Results.NotFound();
            var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = PackageStorage.MaxRequestBytes;
            if (http.Request.ContentLength > PackageStorage.MaxRequestBytes) return Api.Error(413, "安装包最多 1 GiB。");
            return await storage.PublishAsync(id, http, db, token);
        });
    }
    private static Task<bool> Owns(PlatformDbContext db, HttpContext http, Guid id) => db.Software.AnyAsync(x => x.Id == id && x.OwnerId == http.User.OwnerId());
    private static object View(SoftwareRecord item) => new { item.Id, item.Name, item.Description, item.WebsiteUrl, item.SoftwareKey, item.IsListed };
    private static async Task<IResult> CreateSoftware(AgentSoftwareInput input, HttpContext http, PlatformDbContext db, FeedbackWriteGate gate, CancellationToken token)
    {
        if (!SoftwareIdentity.TryNormalizeKey(input.SoftwareKey, out var key) || string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100 || input.Description?.Length > 2000)
            return Api.Error(400, "请填写稳定软件标识（3–100位）、名称（1–100字）和不超过2000字的描述。");
        if (!SoftwareModule.TryNormalizeWebsite(input.WebsiteUrl, out var website)) return Api.Error(400, "网站地址须为完整的 HTTP 或 HTTPS 地址。");
        var ownerId = http.User.OwnerId();
        await gate.Gate.WaitAsync(token);
        try
        {
            var existing = await db.Software.AsNoTracking().SingleOrDefaultAsync(x => x.OwnerId == ownerId && x.SoftwareKey == key, token);
            if (existing is not null) return Results.Ok(View(existing));
            var id = SoftwareIdentity.IdFor(ownerId, key);
            if (await db.Software.AnyAsync(x => x.Id == id, token)) return Api.Error(409, "软件标识冲突，请检查已有软件。");
            var item = new SoftwareRecord { Id = id, OwnerId = ownerId, SoftwareKey = key, Name = input.Name.Trim(), Description = input.Description?.Trim() ?? "", WebsiteUrl = website, IsListed = website is not null, RequiresRegistrationTicket = true };
            db.Software.Add(item);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 })
            {
                db.ChangeTracker.Clear();
                existing = await db.Software.AsNoTracking().SingleOrDefaultAsync(x => x.OwnerId == ownerId && x.SoftwareKey == key, token);
                if (existing is not null) return Results.Ok(View(existing));
                throw;
            }
            return Results.Created(ApiBase + "/software/" + id, View(item));
        }
        finally { gate.Gate.Release(); }
    }
}
