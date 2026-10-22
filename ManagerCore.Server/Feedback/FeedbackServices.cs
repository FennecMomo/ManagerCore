using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.Feedback;

public sealed class FeedbackWriteGate { public SemaphoreSlim Gate { get; } = new(1, 1); }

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
