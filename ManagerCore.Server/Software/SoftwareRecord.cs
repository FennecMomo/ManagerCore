namespace ManagerCore.Server.Software;

public sealed class SoftwareRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string OwnerId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string? WebsiteUrl { get; set; }
    public bool AcceptsFeedback { get; set; } = true;
    public string? SoftwareKey { get; set; }
    public bool RequiresRegistrationTicket { get; set; }
    public bool IsListed { get; set; } = true;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed record SoftwareInput(string Name, string? Description, bool AcceptsFeedback = true, string? WebsiteUrl = null);
public sealed record WebsiteInput(string? Url);
