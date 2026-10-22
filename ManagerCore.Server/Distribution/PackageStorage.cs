using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ManagerCore.Server.Platform;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace ManagerCore.Server.Distribution;

public sealed partial class PackageStorage(ServerOptions options, ILogger<PackageStorage> logger)
{
    public const long MaxPackageBytes = 1024L * 1024 * 1024;
    public const long MaxRequestBytes = MaxPackageBytes + 64 * 1024;
    private readonly string directory = Path.Combine(options.DataDirectory, "packages");
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".msixbundle", ".zip", ".7z" };
    public string PathFor(Guid id) => Path.Combine(directory, id.ToString("N") + ".package");

    // Run under the platform's exclusive data-directory lease before accepting requests.
    public async Task RecoverAsync(PlatformDbContext db)
    {
        Directory.CreateDirectory(directory);
        var committed = (await db.Releases.Select(x => x.Id).ToArrayAsync()).Select(PathFor).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(directory))
            if ((path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".package", StringComparison.OrdinalIgnoreCase)) && !committed.Contains(path)) Cleanup(path);
    }

    public async Task<IResult> PublishAsync(Guid softwareId, HttpContext http, PlatformDbContext db, CancellationToken token)
    {
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var media) || !media.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)) return Api.Error(415, "请上传 multipart/form-data 安装包。");
        var boundary = HeaderUtilities.RemoveQuotes(media.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128) return Api.Error(400, "上传格式无效。");
        var reader = new MultipartReader(boundary, http.Request.Body) { BodyLengthLimit = MaxPackageBytes, HeadersLengthLimit = 8192, HeadersCountLimit = 16 };
        var release = new SoftwareRelease { SoftwareId = softwareId };
        var temporary = PathFor(release.Id) + ".tmp";
        var committed = false;
        try
        {
            var versionSection = await Next(reader, token);
            if (versionSection is null || !Disposition(versionSection, "version", false, out _)) return Api.Error(400, "第一项须为 version，第二项须为 package 安装包。");
            var versionBuffer = new byte[65]; var count = 0;
            while (count < versionBuffer.Length)
            {
                var read = await Read(versionSection.Body, versionBuffer.AsMemory(count), token);
                if (read == 0) break;
                count += read;
            }
            var versionText = Encoding.UTF8.GetString(versionBuffer, 0, count).Trim();
            if (count == 65 || !VersionPattern().IsMatch(versionText) || !Version.TryParse(versionText, out var version)) return Api.Error(400, "版本格式为三段或四段数字，例如 1.2.0 或 1.2.0.1。");
            release.Version = version.Revision <= 0 ? $"{version.Major}.{version.Minor}.{version.Build}" : version.ToString(4);
            if (await db.Releases.AnyAsync(x => x.SoftwareId == softwareId && x.Version == release.Version, token)) return Api.Error(409, "该版本已发布，请使用新版本号。");
            var package = await Next(reader, token);
            if (package is null || !Disposition(package, "package", true, out var fileName)) return Api.Error(400, "缺少 package 安装包。");
            if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 180 || fileName.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) || !Extensions.Contains(Path.GetExtension(fileName))) return Api.Error(400, "安装包支持 exe、msi、msix、msixbundle、zip、7z，文件名不能包含路径。");
            release.FileName = fileName;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                var buffer = new byte[65536]; int read;
                while ((read = await Read(package.Body, buffer, token)) != 0)
                {
                    release.Size += read;
                    if (release.Size > MaxPackageBytes) return Api.Error(413, "安装包最多 1 GiB。");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                }
            }
            if (release.Size == 0) return Api.Error(400, "安装包不能为空。");
            if (await Next(reader, token) is not null) return Api.Error(400, "每次只允许一个版本和一个安装包。");
            release.Sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            File.Move(temporary, PathFor(release.Id));
            db.Releases.Add(release);
            (await db.Software.SingleAsync(x => x.Id == softwareId, token)).IsListed = true;
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 }) { return Api.Error(409, "该版本已发布，请刷新列表。"); }
            committed = true;
            return Results.Created($"/api/v1/distribution/releases/{release.Id}/download", new { release.Id, release.Version, release.Size, release.Sha256 });
        }
        finally { Cleanup(temporary); if (!committed) Cleanup(PathFor(release.Id)); }
    }
    private void Cleanup(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "安装包临时文件将在重启时重新清理。"); }
    }
    private static bool Disposition(MultipartSection section, string field, bool file, out string name)
    {
        name = "";
        if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var d) || !d.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase) || HeaderUtilities.RemoveQuotes(d.Name).Value != field) return false;
        var hasFile = d.FileName.HasValue || d.FileNameStar.HasValue;
        name = HeaderUtilities.RemoveQuotes(d.FileNameStar.HasValue ? d.FileNameStar : d.FileName).Value ?? "";
        return hasFile == file;
    }
    private static async Task<MultipartSection?> Next(MultipartReader reader, CancellationToken token)
    {
        try { return await reader.ReadNextSectionAsync(token); }
        catch (InvalidDataException) { throw new BadHttpRequestException("上传格式无效。", 400); }
        catch (IOException) when (!token.IsCancellationRequested) { throw new BadHttpRequestException("上传未完整传输或格式无效。", 400); }
    }
    private static async Task<int> Read(Stream input, Memory<byte> buffer, CancellationToken token)
    {
        try { return await input.ReadAsync(buffer, token); }
        catch (InvalidDataException) { throw new BadHttpRequestException("安装包超出大小限制或上传格式无效。", 413); }
        catch (IOException) when (!token.IsCancellationRequested) { throw new BadHttpRequestException("上传未完整传输。", 400); }
    }
    [GeneratedRegex("^[0-9]{1,9}\\.[0-9]{1,9}\\.[0-9]{1,9}(\\.[0-9]{1,9})?$")]
    private static partial Regex VersionPattern();
}
