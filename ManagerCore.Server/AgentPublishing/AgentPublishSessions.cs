using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using ManagerCore.Server.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.AgentPublishing;

public sealed record AgentPublishGrant(string OwnerId, string SecurityStamp, DateTimeOffset ExpiresUtc);

public sealed class AgentPublishSessions(IDataProtectionProvider protection, TimeProvider clock)
{
    private readonly IDataProtector protector = protection.CreateProtector("ManagerCore.AgentPublish.Session.v1");
    public (string Token, DateTimeOffset ExpiresUtc) Create(IdentityUser user)
    {
        var grant = new AgentPublishGrant(user.Id, user.SecurityStamp ?? "", clock.GetUtcNow().AddMinutes(30));
        return (protector.Protect(JsonSerializer.Serialize(grant)), grant.ExpiresUtc);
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
        if (grant is null || grant.ExpiresUtc <= clock.GetUtcNow() || string.IsNullOrEmpty(grant.SecurityStamp)) return null;
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == grant.OwnerId, http.RequestAborted);
        if (user is null || user.SecurityStamp != grant.SecurityStamp) return null;
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(ClaimTypes.Name, user.UserName ?? "")], "AgentPublish"));
    }
}
