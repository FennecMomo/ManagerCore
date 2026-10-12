namespace ManagerCore.Server.Platform;

public sealed class DataDirectoryLease : IDisposable
{
    private readonly FileStream lease;
    public DataDirectoryLease(ServerOptions options)
    {
        Directory.CreateDirectory(options.DataDirectory);
        try { lease = new FileStream(Path.Combine(options.DataDirectory, ".running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new InvalidOperationException("该资料目录正在被另一个 ManagerCore 实例使用；请先停止原实例。", ex); }
    }
    public void Dispose() => lease.Dispose();
}
