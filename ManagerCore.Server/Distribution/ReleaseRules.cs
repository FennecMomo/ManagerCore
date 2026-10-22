using System.Text.RegularExpressions;

namespace ManagerCore.Server.Distribution;

public static partial class ReleaseRules
{
    public static bool TryNormalizeVersion(string? input, out string version)
    {
        version = "";
        var text = input?.Trim();
        if (text is null || !VersionPattern().IsMatch(text) || !Version.TryParse(text, out var parsed)) return false;
        version = parsed.Revision <= 0 ? $"{parsed.Major}.{parsed.Minor}.{parsed.Build}" : parsed.ToString(4);
        return true;
    }

    [GeneratedRegex("^[0-9]{1,9}\\.[0-9]{1,9}\\.[0-9]{1,9}(\\.[0-9]{1,9})?$")]
    private static partial Regex VersionPattern();
}
