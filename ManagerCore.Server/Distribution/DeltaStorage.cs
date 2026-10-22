using System.Security.Cryptography;
using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.Distribution;

public sealed class DeltaStorage(ServerOptions options, ILogger<DeltaStorage> logger)
{
    private readonly string directory = Path.Combine(options.DataDirectory, "deltas");
    public string PathFor(Guid id) => Path.Combine(directory, id.ToString("N") + ".delta");
    public string NewWorkDirectory()
    {
        var path = Path.Combine(directory, "work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public bool IsAvailable(SoftwareDelta delta)
    {
        if (delta.Status != DeltaStatus.Ready || delta.Size <= 0 || string.IsNullOrEmpty(delta.Sha256)) return false;
        try { return new FileInfo(PathFor(delta.Id)) is { Exists: true } file && file.Length == delta.Size; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // Explicit management requests verify bytes; public checks stay cheap and clients verify downloads.
    public async Task<bool> HasMatchingHashAsync(SoftwareDelta delta, CancellationToken token)
    {
        if (!IsAvailable(delta)) return false;
        try
        {
            await using var stream = new FileStream(PathFor(delta.Id), FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return stream.Length == delta.Size && Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).Equals(delta.Sha256, StringComparison.OrdinalIgnoreCase) && stream.Length == delta.Size;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // Program calls this after acquiring DataDirectoryLease and before hosted workers start.
    public async Task RecoverAsync(PlatformDbContext db)
    {
        Directory.CreateDirectory(directory);
        var jobs = await db.Deltas.ToArrayAsync();
        foreach (var job in jobs)
        {
            if (job.Status == DeltaStatus.Building || (job.Status == DeltaStatus.Ready && !IsAvailable(job)))
            {
                job.Status = DeltaStatus.Pending;
                job.Reason = null;
                job.StartedUtc = null;
                job.CompletedUtc = null;
                job.Size = 0;
                job.Sha256 = "";
                job.UpdatedUtc = DateTime.UtcNow;
            }
        }
        await db.SaveChangesAsync();
        var committed = jobs.Where(x => x.Status == DeltaStatus.Ready).Select(x => PathFor(x.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(directory))
            if ((path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".delta", StringComparison.OrdinalIgnoreCase)) && !committed.Contains(path)) CleanupFile(path);
        foreach (var path in Directory.EnumerateDirectories(directory, "work-*"))
            if (Guid.TryParseExact(Path.GetFileName(path)["work-".Length..], "N", out _)) CleanupWorkDirectory(path);
    }

    public DeltaView View(SoftwareDelta delta)
    {
        var available = delta.Status != DeltaStatus.Ready || IsAvailable(delta);
        return new(delta.Id, delta.SoftwareId, delta.FromReleaseId, delta.ToReleaseId,
            delta.FromRelease.Version, delta.ToRelease.Version, delta.Algorithm,
            delta.FromRelease.Sha256, delta.ToRelease.Sha256, delta.ToRelease.Size,
            delta.Size, delta.Sha256, $"/api/v1/distribution/deltas/{delta.Id}/download",
            available ? delta.Status : DeltaStatus.Failed,
            available ? delta.Reason : "补丁文件缺失或大小不符，可重新生成。");
    }

    public void CleanupFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "增量文件将在重启时重新清理。"); }
    }

    public void CleanupWorkDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "增量临时目录将在重启时重新清理。"); }
    }
}
