using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;

namespace ManagerCore.Server.Feedback;

public sealed class FeedbackWriteGate { public SemaphoreSlim Gate { get; } = new(1, 1); }

public sealed class SoftwareSubmissionLimiter(ServerOptions options)
{
    private readonly object gate = new();
    private readonly Dictionary<string, Queue<DateTime>> requests = [];
    public bool Acquire(Guid softwareId, string address)
    {
        lock (gate)
        {
            var now = DateTime.UtcNow;
            foreach (var key in requests.Keys.ToArray())
            {
                while (requests[key].TryPeek(out var time) && time <= now.AddMinutes(-1)) requests[key].Dequeue();
                if (requests[key].Count == 0) requests.Remove(key);
            }
            var identity = softwareId + ":" + address;
            if (!requests.TryGetValue(identity, out var queue)) requests[identity] = queue = new();
            if (queue.Count >= options.SoftwareRequestsPerMinute) return false;
            queue.Enqueue(now); return true;
        }
    }
}

public sealed class AttachmentStorage(ServerOptions options)
{
    public string PendingDirectory => Path.Combine(options.DataDirectory, "attachments", "pending");
    public string ReadyDirectory => Path.Combine(options.DataDirectory, "attachments", "ready");
    public string ReadyPath(Guid id) => Path.Combine(ReadyDirectory, id.ToString("N") + ".dat");
    public void Initialize()
    {
        Directory.CreateDirectory(PendingDirectory); Directory.CreateDirectory(ReadyDirectory);
        // Pending files cannot be referenced by committed feedback. Recover interrupted submissions.
        foreach (var file in Directory.EnumerateFiles(PendingDirectory, "*.tmp")) File.Delete(file);
    }
    public async Task RecoverAsync(PlatformDbContext db)
    {
        var valid = (await db.Attachments.AsNoTracking().Select(x => x.Id).ToArrayAsync()).Select(x => x.ToString("N") + ".dat").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(ReadyDirectory, "*.dat")) if (!valid.Contains(Path.GetFileName(file))) File.Delete(file);
    }
}
