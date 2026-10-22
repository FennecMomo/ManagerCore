using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace ManagerCore.Server.AgentPublishing;

public static class AgentSkillAssets
{
    public const string Name = "managercore-publish";
    public const string SkillPath = "/api/v1/browser/skills/" + Name + "/SKILL.md";
    public const string DownloadPath = "/api/v1/browser/skills/" + Name + "/download";
    public const string ManifestPath = "/api/v1/browser/skills";
    private static readonly (string File, string Resource)[] Files = [
        ("SKILL.md", "ManagerCore.AgentSkill.SKILL.md"),
        ("scripts/publish.py", "ManagerCore.AgentSkill.publish.py"),
        ("references/api.md", "ManagerCore.AgentSkill.api.md")
    ];
    private static readonly Lazy<string> VersionValue = new(ReadVersion);
    private static readonly Lazy<IReadOnlyDictionary<string, string>> HashesValue = new(() => Files.ToDictionary(
        item => item.File, item => Convert.ToHexString(SHA256.HashData(Read(item.Resource))).ToLowerInvariant(), StringComparer.Ordinal));
    public static string Version => VersionValue.Value;
    public static IReadOnlyDictionary<string, string> FileHashes => HashesValue.Value;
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

    // This embedded resource uses a small, fixed frontmatter shape; do not infer a version from the server assembly or body text.
    private static string ReadVersion()
    {
        using var reader = new StringReader(Encoding.UTF8.GetString(Read("ManagerCore.AgentSkill.SKILL.md")).TrimStart('\uFEFF'));
        if (reader.ReadLine() != "---") throw InvalidVersion();
        var inMetadata = false; var sawMetadata = false; var closed = false; string? version = null;
        while (reader.ReadLine() is { } line)
        {
            if (line == "---") { closed = true; break; }
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            if (!char.IsWhiteSpace(line[0]))
            {
                inMetadata = line.TrimEnd() == "metadata:";
                if (inMetadata && sawMetadata) throw InvalidVersion();
                sawMetadata |= inMetadata;
                continue;
            }
            if (!inMetadata || !line.StartsWith("  version:", StringComparison.Ordinal)) continue;
            if (version is not null) throw InvalidVersion();
            var value = line["  version:".Length..].Trim();
            if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\''))) value = value[1..^1];
            if (value.Split('.').Length != 3 || value.Any(character => character != '.' && (character < '0' || character > '9')) ||
                !System.Version.TryParse(value, out _)) throw InvalidVersion();
            version = value;
        }
        return closed && version is not null ? version : throw InvalidVersion();
    }

    private static InvalidOperationException InvalidVersion() => new("Agent skill SKILL.md must declare one three-part metadata.version inside its YAML frontmatter.");
}
