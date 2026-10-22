using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace ManagerCore.Server.AgentPublishing;

public static class AgentSkillAssets
{
    public const string Name = "managercore-publish";
    public const string SkillPath = "/api/v1/browser/skills/" + Name + "/SKILL.md";
    public const string DownloadPath = "/api/v1/browser/skills/" + Name + "/download";
    private static readonly (string File, string Resource)[] Files = [
        ("SKILL.md", "ManagerCore.AgentSkill.SKILL.md"),
        ("scripts/publish.py", "ManagerCore.AgentSkill.publish.py"),
        ("references/api.md", "ManagerCore.AgentSkill.api.md")
    ];
    public static byte[] Read(string resource)
    {
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource) ?? throw new InvalidOperationException("Agent skill resource is missing: " + resource);
        using var output = new MemoryStream(); source.CopyTo(output); return output.ToArray();
    }
    public static readonly Lazy<byte[]> Bundle = new(() =>
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var (file, resource) in Files)
            {
                var entry = zip.CreateEntry(Name + "/" + file);
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var stream = entry.Open(); stream.Write(Read(resource));
            }
        return output.ToArray();
    });
    public static string BundleSha256 => Convert.ToHexString(SHA256.HashData(Bundle.Value)).ToLowerInvariant();
}
