using ManagerCore.Server.Platform;
using ManagerCore.Server.Accounts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace ManagerCore.Server.Distribution;

public static class DistributionModule
{
    public const bool Enabled = true;
    public static IServiceCollection AddDistributionModule(this IServiceCollection services) => services
        .AddSingleton<DeltaStorage>().AddSingleton<DeltaJobs>().AddSingleton<PackageStorage>().AddHostedService<DeltaWorker>();
    public static void MapDistributionModule(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/distribution").RequireAuthorization();
        DeltaApi.MapManagement(group);
        DeltaApi.MapPublic(group);
        group.MapGet("/market", async (PlatformDbContext db) =>
        {
            var software = await db.Software.AsNoTracking().Where(x => x.IsListed).OrderBy(x => x.Name).ToArrayAsync();
            var allReleases = await db.Releases.AsNoTracking().ToArrayAsync();
            var releases = allReleases.GroupBy(x => x.SoftwareId)
                .ToDictionary(x => x.Key, x => x.MaxBy(r => Version.Parse(r.Version))!);
            var packages = allReleases.Where(x => x.ExternalUrl == null).GroupBy(x => x.SoftwareId)
                .ToDictionary(x => x.Key, x => x.MaxBy(r => Version.Parse(r.Version))!);
            var publishers = await DeveloperProfiles.ReadPublishersAsync(db);
            return Results.Ok(new { items = software.Select(x => new
            {
                x.Id, x.Name, x.Description, x.WebsiteUrl, publisher = publishers.GetValueOrDefault(x.OwnerId)?.DisplayName,
                publisherId = x.OwnerId, publisherAvatarUrl = publishers.GetValueOrDefault(x.OwnerId)?.AvatarUrl,
                release = releases.TryGetValue(x.Id, out var latest) ? ReleaseView(latest) : null,
                package = packages.TryGetValue(x.Id, out var package) ? ReleaseView(package) : null
            }) });
        }).AllowAnonymous();
        group.MapGet("/software/{id:guid}/releases", async (Guid id, HttpContext http, PlatformDbContext db) =>
        {
            if (!await Owns(db, http, id)) return Results.NotFound();
            var releases = await db.Releases.AsNoTracking().Where(x => x.SoftwareId == id).ToArrayAsync();
            return Results.Ok(new { items = releases.OrderByDescending(x => Version.Parse(x.Version)).Select(ReleaseView) });
        });
        group.MapPost("/software/{id:guid}/releases", async (Guid id, HttpContext http, PlatformDbContext db, PackageStorage storage, CancellationToken token) =>
        {
            if (!await Owns(db, http, id)) return Results.NotFound();
            var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = PackageStorage.MaxRequestBytes;
            if (http.Request.ContentLength > PackageStorage.MaxRequestBytes) return Api.Error(413, "安装包最多 1 GiB。");
            return await storage.PublishAsync(id, http, db, token);
        });
        group.MapPost("/software/{id:guid}/links", async (Guid id, LinkReleaseInput input, HttpContext http, PlatformDbContext db, CancellationToken token) =>
        {
            if (!await Owns(db, http, id)) return Results.NotFound();
            return await LinkPublishing.PublishAsync(id, input, db, token);
        });
        group.MapGet("/releases/{id:guid}/download", async (Guid id, string? fileName, HttpContext http, PlatformDbContext db, PackageStorage storage) =>
        {
            var release = await db.Releases.AsNoTracking().Include(x => x.Software).SingleOrDefaultAsync(x => x.Id == id);
            if (release is null || (!release.Software.IsListed && (http.User.Identity?.IsAuthenticated != true || release.Software.OwnerId != http.User.OwnerId()))) return Results.NotFound();
            if (release.ExternalUrl is not null) return fileName is not null ? Api.Error(400, "访问地址版本不支持另存文件名。") : Results.Redirect(release.ExternalUrl);
            var downloadName = release.FileName;
            if (fileName is not null && !TryDownloadName(fileName, release.FileName, out downloadName)) return Api.Error(400, "另存文件名须为 1–180 字、不含路径或非法字符，并保持原扩展名。");
            if (!File.Exists(storage.PathFor(id))) return Results.NotFound();
            return Results.File(storage.PathFor(id), "application/octet-stream", downloadName,
                lastModified: new DateTimeOffset(release.PublishedUtc), entityTag: new EntityTagHeaderValue('"' + release.Sha256 + '"'), enableRangeProcessing: true);
        }).AllowAnonymous();
    }
    private static Task<bool> Owns(PlatformDbContext db, HttpContext http, Guid id) => db.Software.AnyAsync(x => x.Id == id && x.OwnerId == http.User.OwnerId());
    private static bool TryDownloadName(string requested, string original, out string name)
    {
        name = requested.Trim();
        if (name.Length is < 1 or > 180 || requested.Any(char.IsControl) || name.Any(c => "<>:\"/\\|?*".Contains(c))) return false;
        var extension = Path.GetExtension(name);
        var originalExtension = Path.GetExtension(original);
        if (extension.Length == 0) name += originalExtension;
        else if (!extension.Equals(originalExtension, StringComparison.OrdinalIgnoreCase)) return false;
        return name.Length <= 180 && !name.EndsWith('.') && !name.EndsWith(' ');
    }
    internal static object ReleaseView(SoftwareRelease x) => new
    {
        x.Id, x.SoftwareId, x.Version, x.FileName, x.Size, x.Sha256, x.PublishedUtc,
        kind = x.ExternalUrl is null ? "package" : "link",
        url = x.ExternalUrl ?? $"/api/v1/distribution/releases/{x.Id}/download",
        downloadUrl = x.ExternalUrl ?? $"/api/v1/distribution/releases/{x.Id}/download"
    };
}
