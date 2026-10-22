using ManagerCore.Server.Software;
using ManagerCore.Updates;

namespace ManagerCore.Server.Distribution;

public sealed class SoftwareDelta
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SoftwareId { get; set; }
    public SoftwareRecord Software { get; set; } = null!;
    public Guid FromReleaseId { get; set; }
    public SoftwareRelease FromRelease { get; set; } = null!;
    public Guid ToReleaseId { get; set; }
    public SoftwareRelease ToRelease { get; set; } = null!;
    public string Algorithm { get; set; } = BinaryDelta.Algorithm;
    public string Status { get; set; } = DeltaStatus.Pending;
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string? Reason { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? StartedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
}

public static class DeltaStatus
{
    public const string Pending = "pending";
    public const string Building = "building";
    public const string Ready = "ready";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
}

public sealed record DeltaInput(string FromVersion, string ToVersion);

public sealed record DeltaView(Guid Id, Guid SoftwareId, Guid FromReleaseId, Guid ToReleaseId,
    string FromVersion, string ToVersion, string Algorithm, string FromSha256, string ToSha256,
    long ToSize, long PatchSize, string PatchSha256, string PatchUrl, string Status, string? Reason);
