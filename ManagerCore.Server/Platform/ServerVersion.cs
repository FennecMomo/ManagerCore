namespace ManagerCore.Server.Platform;

public static class ServerVersion
{
    public static string Current { get; } = typeof(ServerVersion).Assembly.GetName().Version is { } version ? $"{version.Major}.{version.Minor}.{version.Build}" : "0.1.0";
}
