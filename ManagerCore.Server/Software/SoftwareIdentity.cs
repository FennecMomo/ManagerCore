using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ManagerCore.Server.Software;

public static partial class SoftwareIdentity
{
    public static bool TryNormalizeKey(string? input, out string key)
    {
        key = input?.Trim().ToLowerInvariant() ?? "";
        return KeyPattern().IsMatch(key);
    }
    public static Guid IdFor(string ownerId, string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes("ManagerCore.Software.v1:" + ownerId + ":" + key)).AsSpan(0, 16));
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{2,99}$")]
    private static partial Regex KeyPattern();
}
