using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ManagerCore.Server.Feedback;
using ManagerCore.Server.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.Software;

public sealed record RegistrationInput(string SoftwareKey, string Name, Guid? SoftwareId = null);
public sealed record RegistrationGrant(string OwnerId, Guid SoftwareId, string SoftwareKey, string Name);

// A distributable, single-software submission capability; never an account management credential.
public sealed partial class FeedbackRegistration(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("ManagerCore.Software.FeedbackRegistration.v1");
    public string Protect(RegistrationGrant grant) => protector.Protect(JsonSerializer.Serialize(grant));
    public RegistrationGrant? Read(HttpContext http)
    {
        var value = http.Request.Headers["X-Software-Registration"].ToString();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length > 4096) throw new FeedbackException(404, "软件接入凭据无效。");
        try { return JsonSerializer.Deserialize<RegistrationGrant>(protector.Unprotect(value)) ?? throw new CryptographicException(); }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { throw new FeedbackException(404, "软件接入凭据无效。"); }
    }
    public static async Task<IResult> Issue(RegistrationInput input, HttpContext http, PlatformDbContext db, FeedbackRegistration registration)
    {
        var key = input.SoftwareKey?.Trim().ToLowerInvariant();
        if (key is null || !KeyPattern().IsMatch(key) || string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 100)
            return Api.Error(400, "稳定标识须为 3–100 位字母、数字、点、下划线或连字符；名称为 1–100 字。");
        var owner = http.User.OwnerId();
        var existing = await db.Software.AsNoTracking().SingleOrDefaultAsync(x => x.OwnerId == owner && x.SoftwareKey == key);
        if (input.SoftwareId is { } requested)
        {
            var target = await db.Software.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requested && x.OwnerId == owner);
            if (target is null) return Results.NotFound();
            if ((target.SoftwareKey is not null && target.SoftwareKey != key) || (existing is not null && existing.Id != requested)) return Api.Error(409, "稳定标识已绑定其他软件。");
            existing = target;
        }
        var id = existing?.Id ?? new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("ManagerCore.Software.v1:" + owner + ":" + key)).AsSpan(0, 16));
        var grant = new RegistrationGrant(owner, id, key, existing?.Name ?? input.Name.Trim());
        return Results.Ok(new { softwareId = id, softwareKey = key, registrationToken = registration.Protect(grant), registered = existing is not null });
    }
    public static async Task<SoftwareRecord?> Resolve(PlatformDbContext db, Guid id, RegistrationGrant? grant, CancellationToken token)
    {
        var software = await db.Software.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
        if (grant is null)
        {
            if (software is null || software.RequiresRegistrationTicket) throw new FeedbackException(404, "软件不存在或缺少接入凭据。");
            return software;
        }
        if (grant.SoftwareId != id || !await db.Users.AnyAsync(x => x.Id == grant.OwnerId, token)) throw new FeedbackException(404, "软件接入凭据无效。");
        if (software is not null && (software.OwnerId != grant.OwnerId || (software.SoftwareKey is not null && software.SoftwareKey != grant.SoftwareKey))) throw new FeedbackException(404, "软件接入凭据不匹配。");
        if (await db.Software.AnyAsync(x => x.OwnerId == grant.OwnerId && x.SoftwareKey == grant.SoftwareKey && x.Id != id, token)) throw new FeedbackException(409, "稳定标识已绑定其他软件。");
        return software;
    }
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{2,99}$")]
    private static partial Regex KeyPattern();
}
