namespace ManagerCore.Server.Accounts;

public sealed class DeveloperProfile
{
    public string OwnerId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Bio { get; set; } = "";
    public string ContactEmail { get; set; } = "";
    public string Website { get; set; } = "";
    public byte[]? AvatarData { get; set; }
    public string? AvatarContentType { get; set; }
    public string? AvatarRevision { get; set; }
}

public sealed record DeveloperProfileInput(string? Nickname, string? Bio, string? ContactEmail, string? Website);
public sealed record DeveloperProfileResponse(string Id, string Username, string Nickname, string DisplayName,
    string Bio, string ContactEmail, string Website, string? AvatarUrl);
public sealed record PublisherProfile(string DisplayName, string? AvatarUrl);
public sealed class DeveloperProfileWriteGate { public SemaphoreSlim Gate { get; } = new(1, 1); }
