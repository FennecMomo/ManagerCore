using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using ManagerCore.Server.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.AgentPublishing;

public sealed record AgentPublishGrant(string OwnerId);

public sealed class AgentPublishSessions(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("ManagerCore.AgentPublish.Session.v1");
    public string Create(IdentityUser user)
    {
        return protector.Protect(JsonSerializer.Serialize(new AgentPublishGrant(user.Id)));
    }
    public async Task<ClaimsPrincipal?> AuthenticateAsync(HttpContext http, PlatformDbContext db)
    {
        var header = http.Request.Headers.Authorization;
        if (header.Count != 1) return null;
        var value = header[0];
        if (value is null || value.Length > 4096 || !value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var token = value[7..];
        if (token.Length == 0 || token.Any(char.IsWhiteSpace)) return null;
        AgentPublishGrant? grant;
        try { grant = JsonSerializer.Deserialize<AgentPublishGrant>(protector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException) { return null; }
        if (grant is null || string.IsNullOrWhiteSpace(grant.OwnerId)) return null;
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == grant.OwnerId, http.RequestAborted);
        if (user is null) return null;
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.Name, user.UserName ?? "")], "AgentPublish"));
    }
}
