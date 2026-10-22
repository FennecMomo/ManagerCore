using System.Text.Json;
using System.Text.RegularExpressions;
using ManagerCore.Server.Accounts;
using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace ManagerCore.Server.Distribution;

public static class DeltaApi
{
    // Both the cookie-authenticated distribution group and the Agent Bearer group use these handlers.
    public static void MapManagement(RouteGroupBuilder group)
    {
        group.MapGet("/software/{id:guid}/deltas", async (Guid id, HttpContext http, PlatformDbContext db, DeltaStorage storage, CancellationToken token) =>
        {
            if (!await Owns(db, http, id, token)) return Results.NotFound();
            var jobs = await db.Deltas.AsNoTracking().Include(x => x.FromRelease).Include(x => x.ToRelease)
                .Where(x => x.SoftwareId == id).OrderByDescending(x => x.CreatedUtc).ToArrayAsync(token);
            return Results.Ok(new { items = jobs.Select(storage.View) });
        });
        group.MapPost("/software/{id:guid}/deltas", async (Guid id, HttpContext http, PlatformDbContext db, DeltaJobs jobs, CancellationToken token) =>
        {
            if (!await Owns(db, http, id, token)) return Results.NotFound();
            if (!http.Request.HasJsonContentType()) return Api.Error(415, "请使用 JSON 填写基版本和目标版本。");
            DeltaInput? input;
            try { input = await http.Request.ReadFromJsonAsync<DeltaInput>(token); }
            catch (JsonException) { return Api.Error(400, "增量任务 JSON 格式无效。"); }
            return input is null ? Api.Error(400, "请填写基版本和目标版本。") : await jobs.QueueAsync(id, input, db, token);
        });
    }

    public static void MapPublic(RouteGroupBuilder group)
    {
        group.MapGet("/software/{id:guid}/updates", UpdatesAsync).AllowAnonymous();
        group.MapGet("/deltas/{id:guid}/download", async (Guid id, HttpContext http, PlatformDbContext db, DeltaStorage storage, CancellationToken token) =>
        {
            var job = await db.Deltas.AsNoTracking().Include(x => x.Software).Include(x => x.FromRelease).Include(x => x.ToRelease).SingleOrDefaultAsync(x => x.Id == id, token);
            if (job is null || (!job.Software.IsListed && (http.User.Identity?.IsAuthenticated != true || job.Software.OwnerId != http.User.OwnerId())) || !storage.IsAvailable(job)) return Results.NotFound();
            return Results.File(storage.PathFor(id), "application/octet-stream", $"{job.FromRelease.Version}-to-{job.ToRelease.Version}.xdelta",
                lastModified: new DateTimeOffset(job.CompletedUtc ?? job.UpdatedUtc), entityTag: new EntityTagHeaderValue('"' + job.Sha256 + '"'), enableRangeProcessing: true);
        }).AllowAnonymous();
    }

    private static async Task<IResult> UpdatesAsync(Guid id, string? currentVersion, string? baseSha256, PlatformDbContext db, DeltaStorage storage, CancellationToken token)
    {
        if (!await db.Software.AnyAsync(x => x.Id == id && x.IsListed, token)) return Results.NotFound();
        if (!ReleaseRules.TryNormalizeVersion(currentVersion, out var current)) return Api.Error(400, "请填写当前版本，新安装可使用 0.0.0。");
        var baseHash = baseSha256?.Trim().ToLowerInvariant();
        if (baseHash is not null && !Regex.IsMatch(baseHash, "^[0-9a-f]{64}$")) return Api.Error(400, "当前完整包的 SHA-256 无效。");
        var releases = await db.Releases.AsNoTracking().Where(x => x.SoftwareId == id).ToArrayAsync(token);
        var latest = releases.MaxBy(x => Version.Parse(x.Version));
        var updateAvailable = latest is not null && Version.Parse(latest.Version) > Version.Parse(current);
        DeltaView? delta = null;
        if (latest is not null && updateAvailable && latest.ExternalUrl is null && !string.IsNullOrEmpty(baseHash))
        {
            var match = await db.Deltas.AsNoTracking().Include(x => x.FromRelease).Include(x => x.ToRelease)
                .SingleOrDefaultAsync(x => x.SoftwareId == id && x.ToReleaseId == latest.Id && x.Status == DeltaStatus.Ready && x.FromRelease.Version == current && x.FromRelease.Sha256 == baseHash, token);
            if (match is not null && storage.IsAvailable(match)) delta = storage.View(match);
        }
        return Results.Ok(new
        {
            schema = 1, softwareId = id, currentVersion = current, updateAvailable,
            latest = latest is null ? null : DistributionModule.ReleaseView(latest),
            fullPackage = latest is not null && updateAvailable && latest.ExternalUrl is null ? DistributionModule.ReleaseView(latest) : null,
            delta
        });
    }

    private static Task<bool> Owns(PlatformDbContext db, HttpContext http, Guid id, CancellationToken token) =>
        db.Software.AnyAsync(x => x.Id == id && x.OwnerId == http.User.OwnerId(), token);
}
