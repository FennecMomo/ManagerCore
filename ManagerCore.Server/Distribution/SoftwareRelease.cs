using ManagerCore.Server.Software;

namespace ManagerCore.Server.Distribution;

public sealed class SoftwareRelease
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SoftwareId { get; set; }
    public SoftwareRecord Software { get; set; } = null!;
    public string Version { get; set; } = "";
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string? ExternalUrl { get; set; }
    public DateTime PublishedUtc { get; set; } = DateTime.UtcNow;
}
