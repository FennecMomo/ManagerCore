using ManagerCore.Server.Platform;
using ManagerCore.Server.Software;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.Distribution;

public sealed record LinkReleaseInput(string Version, string Url);

// Callers authenticate and verify software ownership before entering the shared publisher.
public static class LinkPublishing
{
    public static async Task<IResult> PublishAsync(Guid softwareId, LinkReleaseInput input, PlatformDbContext db, CancellationToken token)
    {
        if (!ReleaseRules.TryNormalizeVersion(input.Version, out var version))
            return Api.Error(400, "版本格式为三段或四段数字，例如 1.2.0 或 1.2.0.1。");
        if (!SoftwareModule.TryNormalizeWebsite(input.Url, out var website) || website is null)
            return Api.Error(400, "访问地址须为完整的 HTTP 或 HTTPS 地址。");
        if (await db.Releases.AnyAsync(x => x.SoftwareId == softwareId && x.Version == version, token))
            return Api.Error(409, "该版本已发布，请使用新版本号。");
        var software = await db.Software.SingleOrDefaultAsync(x => x.Id == softwareId, token);
        if (software is null) return Results.NotFound();
        var release = new SoftwareRelease { SoftwareId = softwareId, Version = version, ExternalUrl = website };
        db.Releases.Add(release);
        software.IsListed = true;
        software.WebsiteUrl = website;
        software.UpdatedUtc = DateTime.UtcNow;
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 })
        {
            return Api.Error(409, "该版本已发布，请刷新列表。");
        }
        return Results.Created($"/api/v1/distribution/releases/{release.Id}/download", DistributionModule.ReleaseView(release));
    }
}
