using System.Text.Json.Serialization;

namespace ManagerCore.Updates;

/// <summary>The schema 1 response from ManagerCore's public update endpoint.</summary>
public sealed record UpdateCheckResponse
{
    public int Schema { get; init; }
    public Guid SoftwareId { get; init; }
    public string CurrentVersion { get; init; } = "";
    public bool UpdateAvailable { get; init; }
    public UpdateRelease? Latest { get; init; }
    public UpdateRelease? FullPackage { get; init; }
    public UpdateDelta? Delta { get; init; }

    /// <summary>Set by CheckAsync; retained for resolving relative package and patch URLs.</summary>
    [JsonIgnore]
    public Uri? ServerBase { get; init; }
}

public sealed record UpdateRelease
{
    public Guid Id { get; init; }
    public Guid SoftwareId { get; init; }
    public string Version { get; init; } = "";
    public string FileName { get; init; } = "";
    public long Size { get; init; }
    public string? Sha256 { get; init; }
    public string Kind { get; init; } = "";
    public string? Url { get; init; }
    public string DownloadUrl { get; init; } = "";
}

public sealed record UpdateDelta
{
    public Guid Id { get; init; }
    public Guid SoftwareId { get; init; }
    public Guid FromReleaseId { get; init; }
    public Guid ToReleaseId { get; init; }
    public string FromVersion { get; init; } = "";
    public string ToVersion { get; init; } = "";
    public string Algorithm { get; init; } = "";
    public string FromSha256 { get; init; } = "";
    public string ToSha256 { get; init; } = "";
    public long ToSize { get; init; }
    public long PatchSize { get; init; }
    public string PatchSha256 { get; init; } = "";
    public string PatchUrl { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Reason { get; init; }
}

/// <param name="Path">Verified staged package; the original baseline has not been replaced.</param>
/// <param name="Method">One of delta, full, or cache.</param>
/// <param name="FallbackReason">Why a full download was chosen after a delta was unavailable or failed.</param>
public sealed record PreparedUpdate(string Path, string Method, string? FallbackReason = null);
