using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.Software;

public static class SoftwareModule
{
    public static void MapSoftware(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/software").RequireAuthorization();
        group.MapPost("/feedback-registration", FeedbackRegistration.Issue).Csrf();
        group.MapGet("/", async (HttpContext http, PlatformDbContext db) => Results.Ok(new { items = await db.Software.AsNoTracking().Where(x => x.OwnerId == http.User.OwnerId()).OrderByDescending(x => x.CreatedUtc).Select(x => new { x.Id, x.Name, x.Description, x.AcceptsFeedback, x.SoftwareKey, x.IsListed, x.RequiresRegistrationTicket, x.CreatedUtc, x.UpdatedUtc }).ToArrayAsync() }));
        group.MapGet("/{id:guid}", async (Guid id, HttpContext http, PlatformDbContext db) =>
        {
            var item = await db.Software.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == http.User.OwnerId());
            return item is null ? Results.NotFound() : Results.Ok(View(item));
        });
        group.MapPost("/", async (SoftwareInput input, HttpContext http, PlatformDbContext db) =>
        {
            if (Validate(input) is { } error) return Api.Error(400, error);
            var item = new SoftwareRecord { Name = input.Name.Trim(), Description = input.Description?.Trim() ?? "", AcceptsFeedback = input.AcceptsFeedback, OwnerId = http.User.OwnerId() };
            db.Software.Add(item); await db.SaveChangesAsync();
            return Results.Created($"/api/v1/software/{item.Id}", View(item));
        }).Csrf();
        group.MapPatch("/{id:guid}", async (Guid id, SoftwareInput input, HttpContext http, PlatformDbContext db) =>
        {
            var item = await db.Software.SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == http.User.OwnerId());
            if (item is null) return Results.NotFound();
            if (Validate(input) is { } error) return Api.Error(400, error);
            item.Name = input.Name.Trim(); item.Description = input.Description?.Trim() ?? ""; item.AcceptsFeedback = input.AcceptsFeedback; item.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(); return Results.Ok(View(item));
        }).Csrf();
    }
    private static object View(SoftwareRecord x) => new { x.Id, x.Name, x.Description, x.AcceptsFeedback, x.SoftwareKey, x.IsListed, x.RequiresRegistrationTicket, x.CreatedUtc, x.UpdatedUtc };
    private static string? Validate(SoftwareInput input) => string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100 ? "软件名称须为 1–100 字。" : input.Description?.Length > 2000 ? "软件描述最多 2000 字。" : null;
}
