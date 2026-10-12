using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace ManagerCore.Server.Feedback;

public static class SubmissionReader
{
    public static async Task<(Submission Submission, List<StagedAttachment> Files)> ReadAsync(HttpContext http, AttachmentStorage storage,
        Func<Submission, Task> preflight, List<StagedAttachment> staged, CancellationToken token)
    {
        if (http.Request.HasJsonContentType())
        {
            if (http.Request.ContentLength > 64 * 1024) throw new FeedbackException(413, "反馈资料过大。");
            var bytes = await ReadBoundedAsync(http.Request.Body, 64 * 1024, token);
            var input = FeedbackRules.Normalize(JsonSerializer.Deserialize<Submission>(bytes, FeedbackRules.Json));
            await preflight(input); return (input, staged);
        }
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var media) || !media.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)) throw new FeedbackException(415, "请使用 JSON 或 multipart/form-data 提交反馈。");
        var boundary = HeaderUtilities.RemoveQuotes(media.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128) throw new FeedbackException(400, "multipart 边界无效。");
        var reader = new MultipartReader(boundary, http.Request.Body) { BodyLengthLimit = FeedbackRules.MaxRequestBytes, HeadersLengthLimit = 8192, HeadersCountLimit = 16 };
        var first = await NextSectionAsync(reader, token);
        if (first is null || !ContentDispositionHeaderValue.TryParse(first.ContentDisposition, out var metadataDisposition) || HeaderUtilities.RemoveQuotes(metadataDisposition.Name).Value != "metadata" || metadataDisposition.FileName.HasValue || metadataDisposition.FileNameStar.HasValue) throw new FeedbackException(400, "multipart 第一项必须是 metadata JSON。");
        var metadata = await ReadBoundedAsync(first.Body, 64 * 1024, token);
        var submission = FeedbackRules.Normalize(JsonSerializer.Deserialize<Submission>(metadata, FeedbackRules.Json));
        await preflight(submission);
        long total = 0;
        while (await NextSectionAsync(reader, token) is { } section)
        {
            if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase) || (!disposition.FileName.HasValue && !disposition.FileNameStar.HasValue)) throw new FeedbackException(400, "metadata 后仅允许附件文件。");
            if (staged.Count >= 10) throw new FeedbackException(400, "最多添加 10 个附件。");
            var name = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName).Value ?? "";
            var image = FeedbackRules.ValidateFileName(name);
            var max = (image ? 10L : 25L) * 1024 * 1024;
            var id = Guid.NewGuid(); var path = Path.Combine(storage.PendingDirectory, id.ToString("N") + ".tmp");
            // Track before writing so cancellation and bad multipart can always remove this file.
            staged.Add(new(id, name, path, 0, "", image));
            long size = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                var buffer = new byte[65536]; int read;
                while ((read = await ReadInputAsync(section.Body, buffer, token)) != 0)
                {
                    size += read; total += read;
                    if (size > max || total > FeedbackRules.MaxTotalBytes) throw new FeedbackException(413, "附件大小超出限制。");
                    hash.AppendData(buffer, 0, read); await output.WriteAsync(buffer.AsMemory(0, read), token);
                }
            }
            if (size == 0) throw new FeedbackException(400, "附件不能为空。");
            staged[^1] = new(id, name, path, size, Convert.ToHexString(hash.GetHashAndReset()), image);
        }
        return (submission, staged);
    }
    private static async Task<byte[]> ReadBoundedAsync(Stream source, int max, CancellationToken token)
    {
        using var target = new MemoryStream(); var buffer = new byte[8192]; int count;
        while ((count = await ReadInputAsync(source, buffer, token)) != 0) { if (target.Length + count > max) throw new FeedbackException(413, "反馈资料过大。"); await target.WriteAsync(buffer.AsMemory(0, count), token); }
        return target.ToArray();
    }
    private static async Task<MultipartSection?> NextSectionAsync(MultipartReader reader, CancellationToken token)
    {
        try { return await reader.ReadNextSectionAsync(token); }
        catch (BadHttpRequestException) { throw; }
        catch (IOException) when (!token.IsCancellationRequested) { throw new FeedbackException(400, "multipart 请求未完整传输。"); }
    }
    private static async Task<int> ReadInputAsync(Stream source, Memory<byte> buffer, CancellationToken token)
    {
        try { return await source.ReadAsync(buffer, token); }
        catch (BadHttpRequestException) { throw; }
        catch (IOException) when (!token.IsCancellationRequested) { throw new FeedbackException(400, "反馈请求未完整传输。"); }
    }
}
