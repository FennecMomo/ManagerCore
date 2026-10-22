using ManagerCore.Server.Platform;
using ManagerCore.Server.Software;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace ManagerCore.Server.Feedback;

public static class FeedbackModule
{
    public static IServiceCollection AddFeedbackModule(this IServiceCollection services) => services.AddSingleton<AttachmentStorage>().AddSingleton<FeedbackWriteGate>().AddSingleton<SoftwareSubmissionLimiter>();
    public static void MapFeedbackModule(this WebApplication app)
    {
        var publicApi = app.MapGroup("/api/v1/feedback");
        publicApi.MapPost("/", Submit).RequireRateLimiting("feedback");
        publicApi.MapGet("/{id:guid}", async (Guid id, HttpContext http, PlatformDbContext db) =>
        {
            var hash = FeedbackRules.TokenHash(http.Request.Headers["X-Feedback-Token"].ToString());
            var issue = await db.Feedback.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
            return issue is null || !FeedbackRules.TokenMatches(issue.TokenHash, hash) ? Results.NotFound() : Results.Ok(FeedbackRules.Receipt(issue));
        }).RequireRateLimiting("feedback");
        publicApi.MapPost("/{id:guid}/close", async (Guid id, HttpContext http, PlatformDbContext db, FeedbackWriteGate writer, CancellationToken token) =>
        {
            var hash = FeedbackRules.TokenHash(http.Request.Headers["X-Feedback-Token"].ToString());
            await writer.Gate.WaitAsync(token);
            try
            {
                var issue = await db.Feedback.SingleOrDefaultAsync(x => x.Id == id, token);
                if (issue is null || !FeedbackRules.TokenMatches(issue.TokenHash, hash)) return Results.NotFound();
                if (issue.Status is not (FeedbackStatus.Completed or FeedbackStatus.UserClosed))
                {
                    issue.Status = FeedbackStatus.UserClosed; issue.UpdatedUtc = DateTime.UtcNow; issue.Revision++;
                    await db.SaveChangesAsync(token);
                }
                return Results.Ok(FeedbackRules.Receipt(issue));
            }
            finally { writer.Gate.Release(); }
        }).RequireRateLimiting("feedback");

        var manage = app.MapGroup("/api/v1/manage/feedback").RequireAuthorization();
        manage.MapGet("/", List);
        manage.MapGet("/stats", async (HttpContext http, PlatformDbContext db) =>
        {
            var counts = await Owned(db, http).GroupBy(x => x.Status).Select(x => new { Status = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Status, x => x.Count);
            return Results.Ok(new { total = counts.Values.Sum(), pendingReview = counts.GetValueOrDefault(FeedbackStatus.PendingReview), accepted = counts.GetValueOrDefault(FeedbackStatus.Accepted), rejected = counts.GetValueOrDefault(FeedbackStatus.Rejected), completed = counts.GetValueOrDefault(FeedbackStatus.Completed), userClosed = counts.GetValueOrDefault(FeedbackStatus.UserClosed) });
        });
        manage.MapGet("/{id:guid}", async (Guid id, HttpContext http, PlatformDbContext db) =>
        {
            var item = await Owned(db, http).AsNoTracking().Include(x => x.Software).Include(x => x.Attachments).SingleOrDefaultAsync(x => x.Id == id);
            return item is null ? Results.NotFound() : Results.Ok(Detail(item));
        });
        manage.MapPatch("/{id:guid}/status", SetStatus).Csrf();
        manage.MapGet("/{id:guid}/attachments/{attachmentId:guid}", async (Guid id, Guid attachmentId, HttpContext http, PlatformDbContext db, AttachmentStorage storage) =>
        {
            var file = await db.Attachments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attachmentId && x.FeedbackId == id && x.Feedback.Software.OwnerId == http.User.OwnerId());
            if (file is null) return Results.NotFound();
            var path = storage.ReadyPath(file.Id);
            if (!File.Exists(path)) return Api.Error(507, "附件存储不可用。");
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            var mime = extension switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".bmp" => "image/bmp", _ => "application/octet-stream" };
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(path, mime, file.IsImage ? null : file.FileName, enableRangeProcessing: true, entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue("\"" + file.Sha256 + "\""));
        });
    }

    private static IQueryable<FeedbackRecord> Owned(PlatformDbContext db, HttpContext http) => db.Feedback.Where(x => x.Software.OwnerId == http.User.OwnerId());
    private static object ListItem(FeedbackRecord x) => new { x.Id, x.SoftwareId, softwareName = x.Software.Name, x.Category, x.Source, x.Title, bodyPreview = x.Body.Length > 240 ? x.Body.Substring(0, 240) : x.Body, x.ReporterName, x.AppVersion, x.Status, x.RejectionReason, x.CreatedUtc, x.UpdatedUtc, attachmentCount = x.Attachments.Count };
    private static object Detail(FeedbackRecord x) => new { x.Id, x.SoftwareId, softwareName = x.Software.Name, x.Category, x.Source, x.Title, x.Body, x.ReporterName, x.AppVersion, x.OsDescription, x.OsArchitecture, x.ProcessArchitecture, x.Status, x.RejectionReason, x.CreatedUtc, x.UpdatedUtc, attachmentCount = x.Attachments.Count, attachments = x.Attachments.OrderBy(a => a.FileName).Select(a => new { a.Id, a.FileName, a.Size, a.Sha256, a.IsImage, url = $"/api/v1/manage/feedback/{x.Id}/attachments/{a.Id}" }) };

    private static async Task<IResult> List(HttpContext http, PlatformDbContext db)
    {
        var query = http.Request.Query; var filtered = Owned(db, http).AsNoTracking();
        var page = 1; var pageSize = 20;
        if ((query.ContainsKey("page") && !int.TryParse(query["page"], out page)) || (query.ContainsKey("pageSize") && !int.TryParse(query["pageSize"], out pageSize)) || page < 1 || page > 1000000 || pageSize is < 1 or > 100) return Api.Error(400, "分页参数无效。");
        if (!string.IsNullOrWhiteSpace(query["softwareId"]))
        {
            if (!Guid.TryParse(query["softwareId"], out var software)) return Api.Error(400, "软件 ID 无效。");
            // Explicit software lookup must have the same isolation as details.
            if (!await db.Software.AnyAsync(x => x.Id == software && x.OwnerId == http.User.OwnerId())) return Results.NotFound();
            filtered = filtered.Where(x => x.SoftwareId == software);
        }
        var statusText = query["status"].ToString();
        if (string.IsNullOrEmpty(statusText) || statusText == "processing") filtered = filtered.Where(x => x.Status == FeedbackStatus.PendingReview || x.Status == FeedbackStatus.Accepted);
        else if (statusText != "all")
        {
            if (!Enum.TryParse<FeedbackStatus>(statusText, false, out var status) || !Enum.IsDefined(status)) return Api.Error(400, "状态无效。");
            filtered = filtered.Where(x => x.Status == status);
        }
        var source = query["source"].ToString();
        if (source.Length > 0 && source != "all")
        {
            if (source is not ("api" or "auto")) return Api.Error(400, "来源无效。");
            filtered = filtered.Where(x => x.Source == source);
        }
        var categoryText = query["category"].ToString();
        if (!string.IsNullOrEmpty(categoryText))
        {
            if (!Enum.TryParse<FeedbackCategory>(categoryText, false, out var category) || !Enum.IsDefined(category)) return Api.Error(400, "分类无效。");
            filtered = filtered.Where(x => x.Category == category);
        }
        var search = query["query"].ToString().Trim();
        if (search.Length > 200) return Api.Error(400, "搜索词最多 200 字。");
        if (search.Length > 0) filtered = filtered.Where(x => x.Title.Contains(search) || x.Body.Contains(search));
        var total = await filtered.CountAsync();
        var items = await filtered.OrderByDescending(x => x.UpdatedUtc).ThenBy(x => x.Id).Skip((page - 1) * pageSize).Take(pageSize).Include(x => x.Software).Include(x => x.Attachments).ToArrayAsync();
        return Results.Ok(new { items = items.Select(ListItem), total, page, pageSize });
    }

    private static async Task<IResult> SetStatus(Guid id, StatusChange input, HttpContext http, PlatformDbContext db, FeedbackWriteGate writer, CancellationToken token)
    {
        if (!Enum.IsDefined(input.Status) || input.Status is FeedbackStatus.UserClosed or FeedbackStatus.PendingReview) return Api.Error(400, "发布者只能接受、拒绝或完成反馈。");
        await writer.Gate.WaitAsync(token);
        try
        {
            var issue = await Owned(db, http).Include(x => x.Software).Include(x => x.Attachments).SingleOrDefaultAsync(x => x.Id == id, token);
            if (issue is null) return Results.NotFound();
            if (issue.Status is FeedbackStatus.Completed or FeedbackStatus.UserClosed)
                return issue.Status == input.Status ? Results.Ok(Detail(issue)) : Api.Error(409, "已结束的反馈不能再次修改。");
            var reason = input.RejectionReason?.Trim();
            if (input.Status == FeedbackStatus.Rejected && (string.IsNullOrEmpty(reason) || reason.Length > 1000)) return Api.Error(400, "拒绝原因必填，最多 1000 字。");
            issue.Status = input.Status; issue.RejectionReason = input.Status == FeedbackStatus.Rejected ? reason : null; issue.UpdatedUtc = DateTime.UtcNow; issue.Revision++;
            await db.SaveChangesAsync(token); return Results.Ok(Detail(issue));
        }
        finally { writer.Gate.Release(); }
    }

    private static async Task<IResult> Submit(HttpContext http, PlatformDbContext db, AttachmentStorage storage, FeedbackWriteGate writer, SoftwareSubmissionLimiter limiter, FeedbackRegistration registration, ILogger<FeedbackRecord> log, CancellationToken token)
    {
        var tokenHash = FeedbackRules.TokenHash(http.Request.Headers["X-Feedback-Token"].ToString());
        var grant = registration.Read(http);
        var staged = new List<StagedAttachment>(); var moved = new List<string>(); var committed = false;
        try
        {
            var (input, files) = await SubmissionReader.ReadAsync(http, storage, async input =>
            {
                if (!limiter.Acquire(input.SoftwareId, http.Connection.RemoteIpAddress?.ToString() ?? "unknown")) { http.Response.Headers.RetryAfter = "60"; throw new FeedbackException(429, "该软件的反馈提交过于频繁，请稍后重试。"); }
                var software = await FeedbackRegistration.Resolve(db, input.SoftwareId, grant, token);
                var existing = await db.Feedback.AsNoTracking().SingleOrDefaultAsync(x => x.SoftwareId == input.SoftwareId && x.SubmissionId == input.SubmissionId, token);
                if (existing is not null && !FeedbackRules.TokenMatches(existing.TokenHash, tokenHash)) throw new FeedbackException(404, "反馈不存在。");
                if (software is { AcceptsFeedback: false } && existing is null) throw new FeedbackException(403, "该软件暂不接收新反馈。");
            }, staged, token);
            var fingerprint = FeedbackRules.Fingerprint(input, files);
            await writer.Gate.WaitAsync(token);
            try
            {
                var software = await FeedbackRegistration.Resolve(db, input.SoftwareId, grant, token);
                var existing = await db.Feedback.AsNoTracking().SingleOrDefaultAsync(x => x.SoftwareId == input.SoftwareId && x.SubmissionId == input.SubmissionId, token);
                if (existing is not null) return Retry(existing, tokenHash, fingerprint);
                if (software is { AcceptsFeedback: false }) throw new FeedbackException(403, "该软件暂不接收新反馈。");
                if (software is null)
                    db.Software.Add(new SoftwareRecord { Id = input.SoftwareId, OwnerId = grant!.OwnerId, SoftwareKey = grant.SoftwareKey, Name = grant.Name, IsListed = false, RequiresRegistrationTicket = true });
                else if (grant is not null && software.SoftwareKey is null)
                {
                    db.Attach(software); software.SoftwareKey = grant.SoftwareKey;
                }
                var issue = new FeedbackRecord { Source = grant is null ? "api" : "auto", SoftwareId = input.SoftwareId, SubmissionId = input.SubmissionId, TokenHash = tokenHash, Fingerprint = fingerprint, Category = input.Category, Title = input.Title, Body = input.Body, ReporterName = input.ReporterName, AppVersion = input.AppVersion, OsDescription = input.OsDescription, OsArchitecture = input.OsArchitecture, ProcessArchitecture = input.ProcessArchitecture };
                foreach (var file in files)
                {
                    var destination = storage.ReadyPath(file.Id); File.Move(file.Path, destination); moved.Add(destination);
                    issue.Attachments.Add(new FeedbackAttachment { Id = file.Id, FileName = file.FileName, Size = file.Size, Sha256 = file.Sha256, IsImage = file.IsImage });
                }
                db.Feedback.Add(issue);
                try { await db.SaveChangesAsync(token); }
                catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19 })
                {
                    db.ChangeTracker.Clear();
                    var raced = await db.Feedback.AsNoTracking().SingleOrDefaultAsync(x => x.SoftwareId == input.SoftwareId && x.SubmissionId == input.SubmissionId, token);
                    if (raced is null) throw;
                    return Retry(raced, tokenHash, fingerprint);
                }
                committed = true;
                return Results.Created($"/api/v1/feedback/{issue.Id}", FeedbackRules.Receipt(issue));
            }
            finally { writer.Gate.Release(); }
        }
        catch (JsonException) { return Api.Error(400, "反馈 JSON 格式无效。"); }
        catch (InvalidDataException) { return Api.Error(400, "multipart 请求无效。"); }
        finally
        {
            foreach (var path in staged.Select(x => x.Path).Concat(committed ? [] : moved))
            {
                try { if (File.Exists(path)) File.Delete(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.LogWarning("临时附件清理失败，将在服务重启时恢复。"); }
            }
        }
    }
    private static IResult Retry(FeedbackRecord existing, string hash, string fingerprint) => !FeedbackRules.TokenMatches(existing.TokenHash, hash) ? Results.NotFound() : existing.Fingerprint != fingerprint ? Api.Error(409, "同一提交 ID 的内容发生变化，请新建提交 ID。") : Results.Ok(FeedbackRules.Receipt(existing));
}
