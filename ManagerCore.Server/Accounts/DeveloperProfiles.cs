using ManagerCore.Server.Platform;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace ManagerCore.Server.Accounts;

public static class DeveloperProfiles
{
    public const int MaxAvatarBytes = 5 * 1024 * 1024;
    private const int MaxAvatarRequestBytes = MaxAvatarBytes + 64 * 1024;

    public static IServiceCollection AddDeveloperProfiles(this IServiceCollection services) => services.AddSingleton<DeveloperProfileWriteGate>();

    public static void MapDeveloperProfiles(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/account").RequireAuthorization();
        group.MapGet("/profile", GetProfile);
        group.MapPatch("/profile", UpdateProfile);
        group.MapPost("/avatar", UploadAvatar);
        group.MapDelete("/avatar", DeleteAvatar);
        app.MapGet("/api/v1/developers/{id}/avatar", async (string id, HttpContext http, PlatformDbContext db, CancellationToken token) =>
        {
            var avatar = await db.DeveloperProfiles.AsNoTracking().Where(x => x.OwnerId == id && x.AvatarData != null)
                .Select(x => new { x.AvatarData, x.AvatarContentType, x.AvatarRevision }).SingleOrDefaultAsync(token);
            if (avatar?.AvatarData is not { Length: > 0 } || avatar.AvatarContentType is null) return Results.NotFound();
            http.Response.Headers.CacheControl = avatar.AvatarRevision is not null && http.Request.Query["v"] == avatar.AvatarRevision
                ? "public,max-age=31536000,immutable" : "no-cache";
            var etag = avatar.AvatarRevision is null ? null : new EntityTagHeaderValue('"' + avatar.AvatarRevision + '"');
            return Results.File(avatar.AvatarData, avatar.AvatarContentType, entityTag: etag);
        }).AllowAnonymous();
    }

    public static async Task<IResult> GetProfile(HttpContext http, PlatformDbContext db, CancellationToken token)
    {
        var response = await ReadProfile(db, http.User.OwnerId(), token);
        return response is null ? Results.Unauthorized() : Results.Ok(response);
    }

    private static async Task<DeveloperProfileResponse?> ReadProfile(PlatformDbContext db, string ownerId, CancellationToken token)
    {
        var data = await (from user in db.Users.AsNoTracking()
            where user.Id == ownerId
            join profile in db.DeveloperProfiles.AsNoTracking() on user.Id equals profile.OwnerId into profiles
            from profile in profiles.DefaultIfEmpty()
            select new
            {
                user.Id, Username = user.UserName ?? "", Nickname = profile == null ? "" : profile.Nickname,
                Bio = profile == null ? "" : profile.Bio, ContactEmail = profile == null ? "" : profile.ContactEmail,
                Website = profile == null ? "" : profile.Website, HasAvatar = profile != null && profile.AvatarData != null,
                AvatarRevision = profile == null ? null : profile.AvatarRevision
            }).SingleOrDefaultAsync(token);
        return data is null ? null : new(data.Id, data.Username, data.Nickname,
            string.IsNullOrWhiteSpace(data.Nickname) ? data.Username : data.Nickname, data.Bio, data.ContactEmail, data.Website,
            AvatarUrl(data.Id, data.HasAvatar, data.AvatarRevision));
    }

    public static async Task<Dictionary<string, PublisherProfile>> ReadPublishersAsync(PlatformDbContext db)
    {
        var data = await (from user in db.Users.AsNoTracking()
            join profile in db.DeveloperProfiles.AsNoTracking() on user.Id equals profile.OwnerId into profiles
            from profile in profiles.DefaultIfEmpty()
            select new
            {
                user.Id, Username = user.UserName ?? "", Nickname = profile == null ? "" : profile.Nickname,
                HasAvatar = profile != null && profile.AvatarData != null, AvatarRevision = profile == null ? null : profile.AvatarRevision
            }).ToArrayAsync();
        return data.ToDictionary(x => x.Id, x => new PublisherProfile(string.IsNullOrWhiteSpace(x.Nickname) ? x.Username : x.Nickname,
            AvatarUrl(x.Id, x.HasAvatar, x.AvatarRevision)));
    }

    private static string? AvatarUrl(string ownerId, bool hasAvatar, string? revision) => !hasAvatar ? null
        : $"/api/v1/developers/{Uri.EscapeDataString(ownerId)}/avatar?v={Uri.EscapeDataString(revision ?? "")}";

    private static async Task<IResult> UpdateProfile(DeveloperProfileInput input, HttpContext http, PlatformDbContext db, DeveloperProfileWriteGate writer, CancellationToken token)
    {
        var nickname = input.Nickname?.Trim() ?? ""; var bio = input.Bio?.Trim() ?? "";
        var email = input.ContactEmail?.Trim() ?? ""; var website = input.Website?.Trim() ?? "";
        if (nickname.Length > 40 || bio.Length > 500 || email.Length > 200 || website.Length > 500)
            return Api.Error(400, "昵称最多 40 字，简介最多 500 字，联系邮箱最多 200 字，网站最多 500 字。");
        if (website.Length > 0 && (!Uri.TryCreate(website, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host)))
            return Api.Error(400, "网站须为完整的 HTTP 或 HTTPS 地址，或留空。");
        await writer.Gate.WaitAsync(token);
        try
        {
            var profile = await FindOrCreate(db, http.User.OwnerId(), token);
            profile.Nickname = nickname; profile.Bio = bio; profile.ContactEmail = email; profile.Website = website;
            await db.SaveChangesAsync(token);
            return await GetProfile(http, db, token);
        }
        finally { writer.Gate.Release(); }
    }

    private static async Task<IResult> UploadAvatar(HttpContext http, PlatformDbContext db, DeveloperProfileWriteGate writer, CancellationToken token)
    {
        if (!http.Request.HasFormContentType || !http.Request.ContentType!.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            return Api.Error(415, "请使用 multipart/form-data 上传 avatar 图片。");
        if (http.Request.ContentLength > MaxAvatarRequestBytes) return Api.Error(413, "头像最多 5 MiB。");
        var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = MaxAvatarRequestBytes;
        http.Features.Set<IFormFeature>(new FormFeature(http.Request, new FormOptions
        {
            MultipartBodyLengthLimit = MaxAvatarRequestBytes,
            MemoryBufferThreshold = MaxAvatarRequestBytes
        }));
        IFormCollection form;
        try { form = await http.Request.ReadFormAsync(token); }
        catch (InvalidDataException ex)
        {
            return ex.Message.Contains("length limit", StringComparison.OrdinalIgnoreCase)
                ? Api.Error(413, "头像最多 5 MiB。") : Api.Error(400, "头像上传格式无效。");
        }
        catch (IOException) when (!token.IsCancellationRequested) { return Api.Error(400, "头像未完整传输。"); }
        if (form.Files.Count != 1 || form.Files[0].Name != "avatar") return Api.Error(400, "请上传一个 avatar 图片文件。");
        var file = form.Files[0];
        if (file.Length == 0) return Api.Error(400, "头像不能为空。");
        if (file.Length > MaxAvatarBytes) return Api.Error(413, "头像最多 5 MiB。");
        await using var bytes = new MemoryStream((int)file.Length);
        await file.CopyToAsync(bytes, token);
        var data = bytes.ToArray();
        var contentType = ImageContentType(data);
        if (contentType is null) return Api.Error(400, "头像支持 PNG、JPEG、GIF、WebP 图片。");
        await writer.Gate.WaitAsync(token);
        try
        {
            var profile = await FindOrCreate(db, http.User.OwnerId(), token);
            profile.AvatarData = data; profile.AvatarContentType = contentType; profile.AvatarRevision = Guid.NewGuid().ToString("N");
            await db.SaveChangesAsync(token);
            return await GetProfile(http, db, token);
        }
        finally { writer.Gate.Release(); }
    }

    private static async Task<IResult> DeleteAvatar(HttpContext http, PlatformDbContext db, DeveloperProfileWriteGate writer, CancellationToken token)
    {
        await writer.Gate.WaitAsync(token);
        try
        {
            var profile = await db.DeveloperProfiles.SingleOrDefaultAsync(x => x.OwnerId == http.User.OwnerId(), token);
            if (profile is not null)
            {
                profile.AvatarData = null; profile.AvatarContentType = null; profile.AvatarRevision = Guid.NewGuid().ToString("N");
                await db.SaveChangesAsync(token);
            }
            return await GetProfile(http, db, token);
        }
        finally { writer.Gate.Release(); }
    }

    private static async Task<DeveloperProfile> FindOrCreate(PlatformDbContext db, string ownerId, CancellationToken token)
    {
        var profile = await db.DeveloperProfiles.SingleOrDefaultAsync(x => x.OwnerId == ownerId, token);
        if (profile is not null) return profile;
        profile = new DeveloperProfile { OwnerId = ownerId }; db.DeveloperProfiles.Add(profile); return profile;
    }

    private static string? ImageContentType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (bytes.StartsWith(new byte[] { 255, 216, 255 })) return "image/jpeg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return "image/gif";
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}
