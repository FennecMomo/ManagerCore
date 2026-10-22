using System.Text.Json;
using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.Software;

public static class SoftwareModule
{
    public static void MapSoftware(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/software").RequireAuthorization();
        group.MapPost("/feedback-registration", FeedbackRegistration.Issue);
        group.MapGet("/", async (HttpContext http, PlatformDbContext db) => Results.Ok(new { items = await db.Software.AsNoTracking().Where(x => x.OwnerId == http.User.OwnerId()).OrderByDescending(x => x.CreatedUtc).Select(x => new { x.Id, x.Name, x.Description, x.WebsiteUrl, x.AcceptsFeedback, x.SoftwareKey, x.IsListed, x.RequiresRegistrationTicket, x.CreatedUtc, x.UpdatedUtc }).ToArrayAsync() }));
        group.MapPut("/{id:guid}/website", UpdateWebsiteAsync);
        group.MapGet("/{id:guid}", async (Guid id, HttpContext http, PlatformDbContext db) =>
        {
            var item = await db.Software.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == http.User.OwnerId());
            return item is null ? Results.NotFound() : Results.Ok(View(item));
        });
        group.MapPost("/", async (SoftwareInput input, HttpContext http, PlatformDbContext db) =>
        {
            if (Validate(input) is { } error) return Api.Error(400, error);
            TryNormalizeWebsite(input.WebsiteUrl, out var website);
            var item = new SoftwareRecord { Name = input.Name.Trim(), Description = input.Description?.Trim() ?? "", WebsiteUrl = website, AcceptsFeedback = input.AcceptsFeedback, OwnerId = http.User.OwnerId() };
            db.Software.Add(item); await db.SaveChangesAsync();
            return Results.Created($"/api/v1/software/{item.Id}", View(item));
        });
        group.MapPatch("/{id:guid}", async (Guid id, SoftwareInput input, HttpContext http, PlatformDbContext db) =>
        {
            var item = await db.Software.SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == http.User.OwnerId());
            if (item is null) return Results.NotFound();
            if (Validate(input) is { } error) return Api.Error(400, error);
            item.Name = input.Name.Trim(); item.Description = input.Description?.Trim() ?? ""; item.AcceptsFeedback = input.AcceptsFeedback; item.UpdatedUtc = DateTime.UtcNow;
            if (input.WebsiteUrl is not null)
            {
                TryNormalizeWebsite(input.WebsiteUrl, out var website);
                item.WebsiteUrl = website;
                if (website is not null) item.IsListed = true;
            }
            await db.SaveChangesAsync(); return Results.Ok(View(item));
        });
    }
    private static object View(SoftwareRecord x) => new { x.Id, x.Name, x.Description, x.WebsiteUrl, x.AcceptsFeedback, x.SoftwareKey, x.IsListed, x.RequiresRegistrationTicket, x.CreatedUtc, x.UpdatedUtc };
    private static string? Validate(SoftwareInput input) => string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100 ? "软件名称须为 1–100 字。" : input.Description?.Length > 2000 ? "软件描述最多 2000 字。" : !TryNormalizeWebsite(input.WebsiteUrl, out _) ? "网站地址须为完整的 HTTP 或 HTTPS 地址。" : null;

    internal static bool TryNormalizeWebsite(string? input, out string? website)
    {
        website = null;
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value)) return true;
        if (value.Any(char.IsControl) || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host)) return false;
        website = uri.AbsoluteUri;
        return true;
    }

    internal static async Task<IResult> UpdateWebsiteAsync(Guid id, HttpContext http, PlatformDbContext db, CancellationToken token)
    {
        var item = await db.Software.SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == http.User.OwnerId(), token);
        if (item is null) return Results.NotFound();
        if (!http.Request.HasJsonContentType()) return Api.Error(415, "请使用 JSON 填写网站地址。");
        WebsiteInput? input;
        try { input = await http.Request.ReadFromJsonAsync<WebsiteInput>(token); }
        catch (JsonException) { return Api.Error(400, "网站地址 JSON 格式无效。"); }
        if (input is null || !TryNormalizeWebsite(input.Url, out var website)) return Api.Error(400, "网站地址须为完整的 HTTP 或 HTTPS 地址，或清空。");
        item.WebsiteUrl = website;
        if (website is not null) item.IsListed = true;
        item.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(token);
        return Results.Ok(View(item));
    }
}
