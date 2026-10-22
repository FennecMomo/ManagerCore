using ManagerCore.Server.Accounts;
using ManagerCore.Server.Platform;
using ManagerCore.Server.Software;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.Feedback;

public static class FeedbackSoftwareCatalog
{
    public static void MapFeedbackSoftwareCatalog(this WebApplication app)
    {
        app.MapGet("/api/v1/feedback/software", async (HttpContext http, PlatformDbContext db, FeedbackRegistration registration) =>
        {
            // Only public, feedback-enabled software is discoverable. The optional
            // registration grant permits submission, not account or feedback access.
            http.Response.Headers.CacheControl = "no-store";
            var software = await db.Software.AsNoTracking()
                .Where(x => x.IsListed && x.AcceptsFeedback && (!x.RequiresRegistrationTicket || x.SoftwareKey != null))
                .OrderBy(x => x.Name).ThenBy(x => x.Id).ToArrayAsync();
            var publishers = await DeveloperProfiles.ReadPublishersAsync(db);
            return Results.Ok(new { items = software.Select(x => new
            {
                x.Id, x.Name, x.Description,
                publisher = publishers.GetValueOrDefault(x.OwnerId)?.DisplayName ?? "",
                registrationToken = x.RequiresRegistrationTicket
                    ? registration.Protect(new RegistrationGrant(x.OwnerId, x.Id, x.SoftwareKey!, x.Name)) : null
            }) });
        }).AllowAnonymous();
    }
}
