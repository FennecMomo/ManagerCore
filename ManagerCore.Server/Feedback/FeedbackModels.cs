using ManagerCore.Server.Software;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ManagerCore.Server.Feedback;

public enum FeedbackCategory { Problem, Suggestion, Experience, Other }
public enum FeedbackStatus { PendingReview, Accepted, Rejected, Completed, UserClosed }

public sealed class FeedbackRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SoftwareId { get; set; }
    public SoftwareRecord Software { get; set; } = null!;
    public Guid SubmissionId { get; set; }
    public string TokenHash { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public FeedbackCategory Category { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Source { get; set; } = "api";
    public string? ReporterName { get; set; }
    public string? AppVersion { get; set; }
    public string? OsDescription { get; set; }
    public string? OsArchitecture { get; set; }
    public string? ProcessArchitecture { get; set; }
    public FeedbackStatus Status { get; set; } = FeedbackStatus.PendingReview;
    public string? RejectionReason { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public int Revision { get; set; }
    public List<FeedbackAttachment> Attachments { get; set; } = [];
}

public sealed class FeedbackAttachment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FeedbackId { get; set; }
    public FeedbackRecord Feedback { get; set; } = null!;
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public bool IsImage { get; set; }
}

public sealed record Submission(Guid SoftwareId, Guid SubmissionId, FeedbackCategory Category, string Title, string Body,
    string? ReporterName = null, string? AppVersion = null, string? OsDescription = null, string? OsArchitecture = null, string? ProcessArchitecture = null);
public sealed record StatusChange(FeedbackStatus Status, string? RejectionReason);
public sealed record StagedAttachment(Guid Id, string FileName, string Path, long Size, string Sha256, bool IsImage);
public sealed class FeedbackException(int status, string message) : Exception(message) { public int Status { get; } = status; }

public static partial class FeedbackRules
{
    public const long MaxRequestBytes = 55L * 1024 * 1024;
    public const long MaxTotalBytes = 50L * 1024 * 1024;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false) } };
    public static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };
    public static readonly HashSet<string> Others = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".log", ".json", ".jsonc", ".csv", ".tsv", ".pdf", ".docx", ".xlsx", ".pptx", ".zip", ".gz", ".tgz" };
    public static Submission Normalize(Submission? input)
    {
        if (input is null || input.SoftwareId == Guid.Empty || input.SubmissionId == Guid.Empty || !Enum.IsDefined(input.Category)) throw new FeedbackException(400, "软件 ID、提交 ID 或分类无效。");
        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Trim().Length > 120 || string.IsNullOrWhiteSpace(input.Body) || input.Body.Trim().Length > 10000) throw new FeedbackException(400, "标题须为 1–120 字，正文须为 1–10000 字。");
        string? Field(string? value, int limit) { if (value?.Length > limit) throw new FeedbackException(400, "反馈环境资料超出长度限制。"); return string.IsNullOrWhiteSpace(value) ? null : value.Trim(); }
        return input with { Title = input.Title.Trim(), Body = input.Body.Trim(), ReporterName = Field(input.ReporterName, 80), AppVersion = Field(input.AppVersion, 40), OsDescription = Field(input.OsDescription, 200), OsArchitecture = Field(input.OsArchitecture, 30), ProcessArchitecture = Field(input.ProcessArchitecture, 30) };
    }
    public static string TokenHash(string? token)
    {
        if (token is null || !TokenPattern().IsMatch(token)) throw new FeedbackException(400, "X-Feedback-Token 必须为 32 字节随机值的 Base64URL 编码。");
        byte[] decoded;
        try { decoded = Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/') + "="); }
        catch (FormatException) { throw new FeedbackException(400, "反馈凭证格式无效。"); }
        if (decoded.Length != 32 || Convert.ToBase64String(decoded).TrimEnd('=').Replace('+', '-').Replace('/', '_') != token) throw new FeedbackException(400, "反馈凭证格式无效。");
        return Convert.ToHexString(SHA256.HashData(decoded));
    }
    public static bool TokenMatches(string stored, string provided) => CryptographicOperations.FixedTimeEquals(Convert.FromHexString(stored), Convert.FromHexString(provided));
    public static bool ValidateFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 180 || name.Any(x => char.IsControl(x) || "\\/:<>\"|?*".Contains(x)) || name.EndsWith('.') || name.EndsWith(' ')) throw new FeedbackException(400, "附件文件名无效。");
        var extension = System.IO.Path.GetExtension(name);
        if (!Images.Contains(extension) && !Others.Contains(extension)) throw new FeedbackException(400, "附件类型不受支持。");
        return Images.Contains(extension);
    }
    public static string Fingerprint(Submission input, IReadOnlyList<StagedAttachment> files)
    {
        var content = JsonSerializer.Serialize(new { input, files = files.Select(x => new { x.FileName, x.Size, x.Sha256 }).OrderBy(x => x.FileName, StringComparer.Ordinal).ThenBy(x => x.Sha256, StringComparer.Ordinal) }, Json);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }
    public static object Receipt(FeedbackRecord x) => new { x.Id, x.SoftwareId, x.SubmissionId, x.Status, x.RejectionReason, x.CreatedUtc, x.UpdatedUtc };
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex TokenPattern();
}
