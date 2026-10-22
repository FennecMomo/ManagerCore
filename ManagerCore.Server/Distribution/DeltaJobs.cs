using System.Security.Cryptography;
using System.Threading.Channels;
using ManagerCore.Server.Platform;
using ManagerCore.Updates;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.Distribution;

// The database is the durable queue; the channel merely wakes the one hosted worker.
public sealed class DeltaJobs(IServiceScopeFactory scopes, DeltaStorage storage, ILogger<DeltaJobs> logger)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public async Task ScheduleForReleaseAsync(SoftwareRelease published, PlatformDbContext db)
    {
        try
        {
            await gate.WaitAsync();
            try
            {
                var releases = await db.Releases.Where(x => x.SoftwareId == published.SoftwareId && x.ExternalUrl == null).ToArrayAsync();
                foreach (var (from, to) in LatestPairs(releases.Where(x => string.Equals(Path.GetExtension(x.FileName), Path.GetExtension(published.FileName), StringComparison.OrdinalIgnoreCase))))
                    await QueuePairAsync(from, to, db, retry: false, CancellationToken.None);
            }
            finally { gate.Release(); }
        }
        catch (Exception ex)
        {
            // A committed complete package must remain a successful publication even if enqueueing fails.
            logger.LogError(ex, "完整安装包已发布，但自动增量任务未能排队。");
        }
    }

    // Run under the data-directory lease after file recovery and before the worker starts.
    // This closes the crash window between committing a complete release and enqueueing its automatic job.
    public async Task BackfillAsync(PlatformDbContext db, CancellationToken token = default)
    {
        await gate.WaitAsync(token);
        try
        {
            var releases = await db.Releases.Where(x => x.ExternalUrl == null).ToArrayAsync(token);
            foreach (var (from, to) in LatestPairs(releases))
                await QueuePairAsync(from, to, db, retry: false, token);
        }
        finally { gate.Release(); }
    }

    private static IEnumerable<(SoftwareRelease From, SoftwareRelease To)> LatestPairs(IEnumerable<SoftwareRelease> releases)
    {
        foreach (var software in releases.GroupBy(x => x.SoftwareId))
            foreach (var extension in software.GroupBy(x => Path.GetExtension(x.FileName), StringComparer.OrdinalIgnoreCase))
            {
                var latest = extension.OrderByDescending(x => Version.Parse(x.Version)).Take(2).ToArray();
                if (latest.Length == 2) yield return (latest[1], latest[0]);
            }
    }

    public async Task<IResult> QueueAsync(Guid softwareId, DeltaInput input, PlatformDbContext db, CancellationToken token)
    {
        if (!ReleaseRules.TryNormalizeVersion(input.FromVersion, out var fromVersion) || !ReleaseRules.TryNormalizeVersion(input.ToVersion, out var toVersion) ||
            Version.Parse(fromVersion) >= Version.Parse(toVersion)) return Api.Error(400, "请填写早于目标版本的完整包基版本。");
        await gate.WaitAsync(token);
        try
        {
            var from = await db.Releases.SingleOrDefaultAsync(x => x.SoftwareId == softwareId && x.Version == fromVersion, token);
            var to = await db.Releases.SingleOrDefaultAsync(x => x.SoftwareId == softwareId && x.Version == toVersion, token);
            if (from is null || to is null) return Results.NotFound();
            if (from.ExternalUrl is not null || to.ExternalUrl is not null) return Api.Error(400, "访问地址版本不能生成增量包。");
            var job = await QueuePairAsync(from, to, db, retry: true, token);
            var view = storage.View(job);
            return job.Status == DeltaStatus.Ready && storage.IsAvailable(job) ? Results.Ok(view) : Results.Accepted(value: view);
        }
        finally { gate.Release(); }
    }

    private async Task<SoftwareDelta> QueuePairAsync(SoftwareRelease from, SoftwareRelease to, PlatformDbContext db, bool retry, CancellationToken token)
    {
        var job = await db.Deltas.Include(x => x.FromRelease).Include(x => x.ToRelease)
            .SingleOrDefaultAsync(x => x.FromReleaseId == from.Id && x.ToReleaseId == to.Id, token);
        if (job is null)
        {
            job = new SoftwareDelta { SoftwareId = to.SoftwareId, FromReleaseId = from.Id, ToReleaseId = to.Id, FromRelease = from, ToRelease = to };
            db.Deltas.Add(job);
        }
        else if (retry && (job.Status is DeltaStatus.Failed or DeltaStatus.Skipped || (job.Status == DeltaStatus.Ready && !await storage.HasMatchingHashAsync(job, token))))
        {
            job.Status = DeltaStatus.Pending;
            job.Reason = null;
            job.Size = 0;
            job.Sha256 = "";
            job.StartedUtc = null;
            job.CompletedUtc = null;
            job.UpdatedUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(token);
        if (job.Status == DeltaStatus.Pending) wake.Writer.TryWrite(true);
        return job;
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
                SoftwareDelta? job;
                await gate.WaitAsync(stoppingToken);
                try
                {
                    job = await db.Deltas.Include(x => x.FromRelease).Include(x => x.ToRelease)
                        .Where(x => x.Status == DeltaStatus.Pending || x.Status == DeltaStatus.Building).OrderBy(x => x.CreatedUtc).FirstOrDefaultAsync(stoppingToken);
                    if (job is not null)
                    {
                        job.Status = DeltaStatus.Building;
                        job.StartedUtc = DateTime.UtcNow;
                        job.UpdatedUtc = DateTime.UtcNow;
                        await db.SaveChangesAsync(stoppingToken);
                    }
                }
                finally { gate.Release(); }
                if (job is null) { await wake.Reader.ReadAsync(stoppingToken); continue; }
                await BuildAsync(job, db, scope.ServiceProvider.GetRequiredService<PackageStorage>(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "增量任务暂时失败，后台将继续检查持久队列。");
                try { await Task.Delay(1000, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        }
    }

    private async Task BuildAsync(SoftwareDelta job, PlatformDbContext db, PackageStorage packages, CancellationToken token)
    {
        string? work = null;
        var committed = false;
        try
        {
            var from = job.FromRelease;
            var to = job.ToRelease;
            if (from.SoftwareId != job.SoftwareId || to.SoftwareId != job.SoftwareId || from.ExternalUrl is not null || to.ExternalUrl is not null || Version.Parse(from.Version) >= Version.Parse(to.Version))
                throw new InvalidDataException("增量任务的基版本或目标版本无效。");
            // Hold read-only shares across generation and verification so the source bytes cannot change.
            await using var source = OpenRead(packages.PathFor(from.Id));
            await using var target = OpenRead(packages.PathFor(to.Id));
            if (!await MatchesAsync(source, from.Size, from.Sha256, token)) throw new InvalidDataException("基版本完整包大小或 SHA-256 不符。");
            if (!await MatchesAsync(target, to.Size, to.Sha256, token)) throw new InvalidDataException("目标完整包大小或 SHA-256 不符。");
            work = storage.NewWorkDirectory();
            var patch = Path.Combine(work, "patch.xdelta");
            var reconstructed = Path.Combine(work, "reconstructed.package");
            await BinaryDelta.CreateAsync(packages.PathFor(from.Id), packages.PathFor(to.Id), patch, token);
            job.Size = new FileInfo(patch).Length;
            if (job.Size <= 0) throw new InvalidDataException("生成的增量包为空。");
            if (job.Size >= to.Size * BinaryDelta.MaxPatchRatio)
            {
                job.Status = DeltaStatus.Skipped;
                job.Reason = "增量包达到完整包的 60%，继续使用完整包。";
                job.Sha256 = "";
            }
            else
            {
                await BinaryDelta.ApplyAsync(packages.PathFor(from.Id), patch, reconstructed, token);
                await using (var rebuilt = OpenRead(reconstructed))
                    if (!await MatchesAsync(rebuilt, to.Size, to.Sha256, token)) throw new InvalidDataException("增量重建结果与目标完整包不符。");
                await using (var patchStream = OpenRead(patch))
                    job.Sha256 = Convert.ToHexString(await SHA256.HashDataAsync(patchStream, token)).ToLowerInvariant();
                File.Move(patch, storage.PathFor(job.Id), overwrite: true);
                job.Status = DeltaStatus.Ready;
                job.Reason = null;
            }
            job.CompletedUtc = DateTime.UtcNow;
            job.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(token);
            committed = job.Status == DeltaStatus.Ready;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "增量包生成失败，完整安装包保持可用。");
            job.Status = DeltaStatus.Failed;
            job.Reason = ex is InvalidDataException ? ex.Message : "增量包生成失败，可重试或继续使用完整包。";
            job.Size = 0;
            job.Sha256 = "";
            job.CompletedUtc = DateTime.UtcNow;
            job.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(token);
        }
        finally
        {
            if (work is not null) storage.CleanupWorkDirectory(work);
            if (!committed) storage.CleanupFile(storage.PathFor(job.Id));
        }
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
    private static async Task<bool> MatchesAsync(FileStream stream, long size, string sha256, CancellationToken token) =>
        stream.Length == size && Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).Equals(sha256, StringComparison.OrdinalIgnoreCase) && stream.Length == size;
}

public sealed class DeltaWorker(DeltaJobs jobs) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => jobs.RunAsync(stoppingToken);
}
