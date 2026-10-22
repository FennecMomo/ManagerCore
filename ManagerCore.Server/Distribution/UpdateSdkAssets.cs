using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using ManagerCore.Server.Platform;

namespace ManagerCore.Server.Distribution;

/// <summary>The same SDK sources used by the service, distributed without a repository checkout.</summary>
public static class UpdateSdkAssets
{
    public const string DownloadPath = "/api/v1/browser/sdks/managercore-updates/download";
    private const string Prefix = "ManagerCore.UpdateSdk/";
    private static readonly Lazy<IReadOnlyDictionary<string, byte[]>> Files = new(() =>
    {
        var assembly = Assembly.GetExecutingAssembly();
        return assembly.GetManifestResourceNames().Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToDictionary(name => name[Prefix.Length..].Replace('\\', '/'), name =>
            {
                using var input = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("Update SDK resource is missing.");
                using var output = new MemoryStream(); input.CopyTo(output); return output.ToArray();
            }, StringComparer.Ordinal);
    });
    public static IReadOnlyDictionary<string, string> FileHashes => Files.Value.ToDictionary(item => item.Key, item => Hash(item.Value));
    public static readonly Lazy<byte[]> Bundle = new(() =>
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var (name, bytes) in Files.Value)
            {
                var entry = zip.CreateEntry(name);
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var stream = entry.Open(); stream.Write(bytes);
            }
        return output.ToArray();
    });
    public static string Sha256 => Hash(Bundle.Value);
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static void MapUpdateSdk(this WebApplication app)
    {
        app.MapGet("/api/v1/browser/sdks/managercore-updates", () => Results.Ok(new
        {
            name = "managercore-updates", version = ServerVersion.Current, platform = "win-x64", algorithm = "xdelta3-3.2.1-lzma",
            downloadPath = DownloadPath, sha256 = Sha256, fileHashes = FileHashes
        })).AllowAnonymous();
        app.MapGet(DownloadPath, () => Results.File(Bundle.Value, "application/zip", "managercore-updates-sdk.zip")).AllowAnonymous();
    }
}
