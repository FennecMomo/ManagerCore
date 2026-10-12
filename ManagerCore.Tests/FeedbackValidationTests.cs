using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ManagerCore.Tests;

public sealed class FeedbackValidationTests
{
    [Theory]
    [InlineData("bad")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA!")]
    public async Task ReceiptTokenMustBeCanonicalBase64UrlFor32Bytes(string token)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "token_owner");
        var software = await Api.CreateSoftware(owner, "凭证校验软件");
        using var anonymous = app.CreateClient();
        using var response = await Api.Submit(anonymous, Api.Draft(software.GetProperty("id").GetString()!), token);
        await Api.Expect(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task InvalidMetadataAndNonexistentSoftwareAreRejected()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "metadata_owner");
        var software = await Api.CreateSoftware(owner, "资料校验软件");
        using var anonymous = app.CreateClient();
        var draft = Api.Draft(software.GetProperty("id").GetString()!);
        foreach (var invalid in new[]
        {
            draft with { Title = " " }, draft with { Body = "" }, draft with { Title = new string('t', 121) },
            draft with { Body = new string('b', 10001) }, draft with { Category = "UndefinedCategory" },
            draft with { SubmissionId = "not-a-guid" }
        })
        {
            using var response = await Api.Submit(anonymous, invalid, Api.Token());
            await Api.Expect(response, HttpStatusCode.BadRequest);
        }
        using var nonexistent = await Api.Submit(anonymous, draft with { SoftwareId = Guid.NewGuid().ToString() }, Api.Token());
        await Api.Expect(nonexistent, HttpStatusCode.NotFound);
        using var list = await owner.GetAsync("/api/v1/manage/feedback?status=all");
        Assert.Equal(0, (await Api.Json(list)).GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("malware.exe")]
    [InlineData("../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("C:\\outside.txt")]
    public async Task UnsupportedTypesAndTraversalNamesCannotCreateFeedback(string fileName)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "filename_owner");
        var software = await Api.CreateSoftware(owner, "附件校验软件");
        using var anonymous = app.CreateClient();
        using var response = await Api.Submit(anonymous, Api.Draft(software.GetProperty("id").GetString()!), Api.Token(), new Upload(fileName, [1, 2, 3]));
        await Api.Expect(response, HttpStatusCode.BadRequest);
        FeedbackWorkflowTests.AssertNoStagedFiles(app.DataDirectory);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(app.DataDirectory, "attachments", "ready")));
    }

    [Fact]
    public async Task EmptyAttachmentsAndExcessiveCountAreRejectedAndCleaned()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "attachment_owner");
        var software = await Api.CreateSoftware(owner, "空与过量附件软件");
        using var anonymous = app.CreateClient();
        var softwareId = software.GetProperty("id").GetString()!;
        using (var empty = await Api.Submit(anonymous, Api.Draft(softwareId), Api.Token(), new Upload("empty.txt", [])))
            await Api.Expect(empty, HttpStatusCode.BadRequest);
        var eleven = Enumerable.Range(0, 11).Select(index => new Upload($"{index}.txt", [1])).ToArray();
        using (var count = await Api.Submit(anonymous, Api.Draft(softwareId), Api.Token(), eleven))
            await Api.Expect(count, HttpStatusCode.BadRequest);
        FeedbackWorkflowTests.AssertNoStagedFiles(app.DataDirectory);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(app.DataDirectory, "attachments", "ready")));
    }

    [Theory]
    [InlineData("oversized.png", 10 * 1024 * 1024 + 1)]
    [InlineData("oversized.zip", 25 * 1024 * 1024 + 1)]
    public async Task PerFileSizeLimitsRejectUploadsWithoutOrphans(string name, int size)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "size_owner");
        var software = await Api.CreateSoftware(owner, "附件大小软件");
        using var anonymous = app.CreateClient();
        using var oversized = await Api.Submit(anonymous, Api.Draft(software.GetProperty("id").GetString()!), Api.Token(), new Upload(name, new byte[size]));
        await Api.Expect(oversized, HttpStatusCode.RequestEntityTooLarge);
        FeedbackWorkflowTests.AssertNoStagedFiles(app.DataDirectory);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(app.DataDirectory, "attachments", "ready")));
    }

    [Fact]
    public async Task TotalAttachmentLimitAppliesAcrossIndividualValidFiles()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "total_owner");
        var software = await Api.CreateSoftware(owner, "附件总量软件");
        using var anonymous = app.CreateClient();
        var uploads = new[]
        {
            new Upload("one.zip", new byte[25 * 1024 * 1024]),
            new Upload("two.zip", new byte[25 * 1024 * 1024]),
            new Upload("extra.txt", [1])
        };
        using var response = await Api.Submit(anonymous, Api.Draft(software.GetProperty("id").GetString()!), Api.Token(), uploads);
        await Api.Expect(response, HttpStatusCode.RequestEntityTooLarge);
        FeedbackWorkflowTests.AssertNoStagedFiles(app.DataDirectory);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(app.DataDirectory, "attachments", "ready")));
    }

    [Fact]
    public async Task TruncatedMultipartCleansAlreadyStagedFilesAndCanRetry()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "truncated_owner");
        var software = await Api.CreateSoftware(owner, "中断上传软件");
        using var anonymous = app.CreateClient();
        var draft = Api.Draft(software.GetProperty("id").GetString()!);
        var token = Api.Token();
        const string boundary = "ManagerCoreInterruptedUploadBoundary";
        var metadata = JsonSerializer.Serialize(draft, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var raw = $"--{boundary}\r\nContent-Disposition: form-data; name=\"metadata\"\r\n\r\n{metadata}\r\n" +
                  $"--{boundary}\r\nContent-Disposition: form-data; name=\"files\"; filename=\"first.txt\"\r\nContent-Type: text/plain\r\n\r\nfirst file data\r\n" +
                  $"--{boundary}\r\nContent-Disposition: form-data; name=\"files\"; filename=\"interrupted.txt\"\r\nContent-Type: text/plain\r\n\r\nbody cut off before closing boundary";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/feedback");
        request.Headers.Add("X-Feedback-Token", token);
        request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(raw));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("multipart/form-data");
        request.Content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue("boundary", boundary));
        using (var response = await anonymous.SendAsync(request)) await Api.Expect(response, HttpStatusCode.BadRequest);
        FeedbackWorkflowTests.AssertNoStagedFiles(app.DataDirectory);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(app.DataDirectory, "attachments", "ready")));
        await Api.SubmitReceipt(anonymous, draft, token, new Upload("first.txt", [1, 2, 3]));
        using var list = await owner.GetAsync("/api/v1/manage/feedback?status=all");
        Assert.Equal(1, (await Api.Json(list)).GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=abc")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("status=Undefined")]
    public async Task InvalidListFiltersReturnBadRequest(string query)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "filter_owner");
        using var response = await owner.GetAsync("/api/v1/manage/feedback?" + query);
        await Api.Expect(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task DefaultProcessingFilterAndStatsMatchOwnerStatuses()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "stats_owner");
        using var other = await Api.Register(app, "stats_other");
        var software = await Api.CreateSoftware(owner, "统计软件");
        var otherSoftware = await Api.CreateSoftware(other, "其他统计软件");
        using var anonymous = app.CreateClient();
        var pending = await Api.SubmitReceipt(anonymous, Api.Draft(software.GetProperty("id").GetString()!), Api.Token());
        var completed = await Api.SubmitReceipt(anonymous, Api.Draft(software.GetProperty("id").GetString()!), Api.Token());
        await Api.SubmitReceipt(anonymous, Api.Draft(otherSoftware.GetProperty("id").GetString()!), Api.Token());
        using (var update = await Api.Mutate(owner, HttpMethod.Patch, $"/api/v1/manage/feedback/{completed.GetProperty("id").GetString()}/status", new { status = "Completed" }))
            await Api.Expect(update, HttpStatusCode.OK);
        using (var processing = await owner.GetAsync("/api/v1/manage/feedback"))
        {
            var result = await Api.Json(processing);
            Assert.Equal(1, result.GetProperty("total").GetInt32());
            Assert.Equal(pending.GetProperty("id").GetString(), result.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetString());
        }
        using (var page = await owner.GetAsync("/api/v1/manage/feedback?status=all&page=2&pageSize=1"))
        {
            var result = await Api.Json(page);
            Assert.Equal(2, result.GetProperty("total").GetInt32());
            Assert.Equal(2, result.GetProperty("page").GetInt32());
            Assert.Single(result.GetProperty("items").EnumerateArray());
        }
        using var stats = await owner.GetAsync("/api/v1/manage/feedback/stats");
        await Api.Expect(stats, HttpStatusCode.OK);
        var counts = await Api.Json(stats);
        Assert.Equal(2, counts.GetProperty("total").GetInt32());
        Assert.Equal(1, counts.GetProperty("pendingReview").GetInt32());
        Assert.Equal(1, counts.GetProperty("completed").GetInt32());
    }
}
