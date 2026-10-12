using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace ManagerCore.Tests;

public sealed class FeedbackWorkflowTests
{
    [Fact]
    public async Task SoftwareAndFeedbackTimestampsStayUtcAcrossReadsRetriesAndRestart()
    {
        using var first = new TestApp();
        using var owner = await Api.Register(first, "utc_owner");
        var software = await Api.CreateSoftware(owner, "UTC 时间软件");
        var softwareId = software.GetProperty("id").GetString()!;
        AssertUtcTimestamps(software);
        using (var softwareRead = await owner.GetAsync($"/api/v1/software/{softwareId}"))
        {
            await Api.Expect(softwareRead, HttpStatusCode.OK);
            var read = await Api.Json(softwareRead);
            AssertUtcTimestamps(read);
            Assert.Equal(software.GetProperty("createdUtc").GetString(), read.GetProperty("createdUtc").GetString());
        }

        using var anonymous = first.CreateClient();
        var draft = Api.Draft(softwareId);
        var token = Api.Token();
        var original = await Api.SubmitReceipt(anonymous, draft, token);
        var id = original.GetProperty("id").GetString()!;
        AssertUtcTimestamps(original);
        var repeated = await Api.SubmitReceipt(anonymous, draft, token);
        AssertSameReceiptTimes(original, repeated);
        using (var query = await Api.Receipt(anonymous, id, token))
        {
            await Api.Expect(query, HttpStatusCode.OK);
            AssertSameReceiptTimes(original, await Api.Json(query));
        }

        first.Factory.Dispose();
        using var restarted = new TestApp(first.DataDirectory);
        using var nextClient = restarted.CreateClient();
        using (var login = await Api.Mutate(nextClient, HttpMethod.Post, "/api/v1/account/login", new { username = "utc_owner", password = Api.Password }))
            await Api.Expect(login, HttpStatusCode.OK);
        using (var softwareRead = await nextClient.GetAsync($"/api/v1/software/{softwareId}"))
        {
            await Api.Expect(softwareRead, HttpStatusCode.OK);
            var read = await Api.Json(softwareRead);
            AssertUtcTimestamps(read);
            Assert.Equal(software.GetProperty("createdUtc").GetString(), read.GetProperty("createdUtc").GetString());
        }
        using (var query = await Api.Receipt(nextClient, id, token))
        {
            await Api.Expect(query, HttpStatusCode.OK);
            AssertSameReceiptTimes(original, await Api.Json(query));
        }
        var afterRestartRetry = await Api.SubmitReceipt(nextClient, draft, token);
        AssertSameReceiptTimes(original, afterRestartRetry);
    }

    private static void AssertUtcTimestamps(System.Text.Json.JsonElement item)
    {
        foreach (var property in new[] { "createdUtc", "updatedUtc" })
        {
            var value = item.GetProperty(property).GetString()!;
            Assert.EndsWith("Z", value);
            Assert.True(DateTimeOffset.TryParse(value, out var parsed), $"无效时间值：{value}");
            Assert.Equal(TimeSpan.Zero, parsed.Offset);
        }
    }

    private static void AssertSameReceiptTimes(System.Text.Json.JsonElement original, System.Text.Json.JsonElement read)
    {
        AssertUtcTimestamps(read);
        Assert.Equal(original.GetProperty("createdUtc").GetString(), read.GetProperty("createdUtc").GetString());
        Assert.Equal(original.GetProperty("updatedUtc").GetString(), read.GetProperty("updatedUtc").GetString());
    }

    [Fact]
    public async Task AnonymousReceiptsRequireTheirSecretAndSurviveRestart()
    {
        using var first = new TestApp();
        using var owner = await Api.Register(first, "receipt_owner");
        var software = await Api.CreateSoftware(owner, "回执软件");
        using var anonymous = first.CreateClient();
        var token = Api.Token();
        var draft = Api.Draft(software.GetProperty("id").GetString()!);
        var receipt = await Api.SubmitReceipt(anonymous, draft, token);
        var id = receipt.GetProperty("id").GetString()!;
        Assert.Equal("PendingReview", receipt.GetProperty("status").GetString());
        using (var wrong = await Api.Receipt(anonymous, id, Api.Token()))
            await Api.Expect(wrong, HttpStatusCode.NotFound);
        using (var wrongClose = await Api.Receipt(anonymous, id, Api.Token(), close: true))
            await Api.Expect(wrongClose, HttpStatusCode.NotFound);
        using (var correct = await Api.Receipt(anonymous, id, token))
        {
            await Api.Expect(correct, HttpStatusCode.OK);
            Assert.Equal(draft.SoftwareId, (await Api.Json(correct)).GetProperty("softwareId").GetString());
        }

        first.Factory.Dispose();
        using var restarted = new TestApp(first.DataDirectory);
        using var nextClient = restarted.CreateClient();
        using var afterRestart = await Api.Receipt(nextClient, id, token);
        await Api.Expect(afterRestart, HttpStatusCode.OK);
        Assert.Equal(id, (await Api.Json(afterRestart)).GetProperty("id").GetString());
        using var retried = await Api.Submit(nextClient, draft, token);
        await Api.Expect(retried, HttpStatusCode.OK);
        Assert.Equal(id, (await Api.Json(retried)).GetProperty("id").GetString());
    }

    [Fact]
    public async Task SubmissionIsIdempotentAndScopesItsKeyToSoftware()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "idempotent_owner");
        var firstSoftware = await Api.CreateSoftware(owner, "软件一");
        var secondSoftware = await Api.CreateSoftware(owner, "软件二");
        using var anonymous = app.CreateClient();
        var token = Api.Token();
        var draft = Api.Draft(firstSoftware.GetProperty("id").GetString()!);
        var first = await Api.SubmitReceipt(anonymous, draft, token);
        var repeated = await Api.SubmitReceipt(anonymous, draft, token);
        Assert.Equal(first.GetProperty("id").GetString(), repeated.GetProperty("id").GetString());
        using (var changed = await Api.Submit(anonymous, draft with { Title = "不同内容" }, token))
            await Api.Expect(changed, HttpStatusCode.Conflict);
        using (var wrongSecret = await Api.Submit(anonymous, draft, Api.Token()))
            await Api.Expect(wrongSecret, HttpStatusCode.NotFound);
        var otherSoftware = await Api.SubmitReceipt(anonymous,
            draft with { SoftwareId = secondSoftware.GetProperty("id").GetString()! }, Api.Token());
        Assert.NotEqual(first.GetProperty("id").GetString(), otherSoftware.GetProperty("id").GetString());
        using var list = await owner.GetAsync("/api/v1/manage/feedback?status=all");
        await Api.Expect(list, HttpStatusCode.OK);
        Assert.Equal(2, (await Api.Json(list)).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task ConcurrentRetriesCreateOneFeedbackAndOneAttachment()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "concurrent_owner");
        var software = await Api.CreateSoftware(owner, "并发软件");
        using var anonymous = app.CreateClient();
        var draft = Api.Draft(software.GetProperty("id").GetString()!);
        var token = Api.Token();
        var upload = new Upload("repeat.txt", Encoding.UTF8.GetBytes("并发附件内容"), "text/plain");
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Api.Submit(anonymous, draft, token, upload)));
        try
        {
            var ids = new List<string>();
            foreach (var response in responses)
            {
                await Api.Expect(response, HttpStatusCode.OK, HttpStatusCode.Created);
                ids.Add((await Api.Json(response)).GetProperty("id").GetString()!);
            }
            Assert.Single(ids.Distinct());
            using var detail = await owner.GetAsync($"/api/v1/manage/feedback/{ids[0]}");
            await Api.Expect(detail, HttpStatusCode.OK);
            Assert.Single((await Api.Json(detail)).GetProperty("attachments").EnumerateArray());
            using var list = await owner.GetAsync("/api/v1/manage/feedback?status=all");
            Assert.Equal(1, (await Api.Json(list)).GetProperty("total").GetInt32());
            AssertNoStagedFiles(app.DataDirectory);
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Fact]
    public async Task PublisherFeedbackAndAttachmentAccessAreIsolatedBySoftwareOwner()
    {
        using var app = new TestApp();
        using var alice = await Api.Register(app, "feedback_alice");
        using var bob = await Api.Register(app, "feedback_bob");
        var aliceSoftware = await Api.CreateSoftware(alice, "Alice 反馈");
        var bobSoftware = await Api.CreateSoftware(bob, "Bob 反馈");
        using var anonymous = app.CreateClient();
        var bytes = Encoding.UTF8.GetBytes("Alice 私有附件");
        var aliceReceipt = await Api.SubmitReceipt(anonymous, Api.Draft(aliceSoftware.GetProperty("id").GetString()!), Api.Token(), new Upload("private.txt", bytes, "text/plain"));
        var bobReceipt = await Api.SubmitReceipt(anonymous, Api.Draft(bobSoftware.GetProperty("id").GetString()!), Api.Token());
        var aliceId = aliceReceipt.GetProperty("id").GetString()!;
        var bobId = bobReceipt.GetProperty("id").GetString()!;
        using (var list = await bob.GetAsync("/api/v1/manage/feedback?status=all"))
        {
            await Api.Expect(list, HttpStatusCode.OK);
            var result = await Api.Json(list);
            Assert.Equal(1, result.GetProperty("total").GetInt32());
            Assert.Equal(bobId, result.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetString());
        }
        using (var filter = await bob.GetAsync($"/api/v1/manage/feedback?status=all&softwareId={aliceSoftware.GetProperty("id").GetString()}"))
            await Api.Expect(filter, HttpStatusCode.NotFound);
        using (var detail = await bob.GetAsync($"/api/v1/manage/feedback/{aliceId}"))
            await Api.Expect(detail, HttpStatusCode.NotFound);
        using (var status = await Api.Mutate(bob, HttpMethod.Patch, $"/api/v1/manage/feedback/{aliceId}/status", new { status = "Accepted" }))
            await Api.Expect(status, HttpStatusCode.NotFound);
        using var ownDetail = await alice.GetAsync($"/api/v1/manage/feedback/{aliceId}");
        await Api.Expect(ownDetail, HttpStatusCode.OK);
        var attachment = (await Api.Json(ownDetail)).GetProperty("attachments").EnumerateArray().Single();
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), attachment.GetProperty("sha256").GetString(), ignoreCase: true);
        var url = attachment.GetProperty("url").GetString()!;
        using (var forbidden = await bob.GetAsync(url)) await Api.Expect(forbidden, HttpStatusCode.NotFound);
        using (var unauthorized = await anonymous.GetAsync(url)) await Api.Expect(unauthorized, HttpStatusCode.Unauthorized);
        using var downloaded = await alice.GetAsync(url);
        await Api.Expect(downloaded, HttpStatusCode.OK);
        Assert.Equal(bytes, await downloaded.Content.ReadAsByteArrayAsync());
        Assert.Equal("private.txt", downloaded.Content.Headers.ContentDisposition?.FileNameStar ?? downloaded.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
    }

    [Fact]
    public async Task RejectionRequiresReasonAndClosingPreservesItAndTerminalStates()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "status_owner");
        var software = await Api.CreateSoftware(owner, "状态软件");
        using var anonymous = app.CreateClient();
        var token = Api.Token();
        var receipt = await Api.SubmitReceipt(anonymous, Api.Draft(software.GetProperty("id").GetString()!), token);
        var id = receipt.GetProperty("id").GetString()!;
        using (var missingReason = await Api.Mutate(owner, HttpMethod.Patch, $"/api/v1/manage/feedback/{id}/status", new { status = "Rejected" }))
            await Api.Expect(missingReason, HttpStatusCode.BadRequest);
        using (var reject = await Api.Mutate(owner, HttpMethod.Patch, $"/api/v1/manage/feedback/{id}/status", new { status = "Rejected", rejectionReason = "无法复现，请补充步骤。" }))
            await Api.Expect(reject, HttpStatusCode.OK);
        using (var beforeClose = await Api.Receipt(anonymous, id, token))
            Assert.Equal("无法复现，请补充步骤。", (await Api.Json(beforeClose)).GetProperty("rejectionReason").GetString());
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var close = await Api.Receipt(anonymous, id, token, close: true);
            await Api.Expect(close, HttpStatusCode.OK);
            var closed = await Api.Json(close);
            Assert.Equal("UserClosed", closed.GetProperty("status").GetString());
            Assert.Equal("无法复现，请补充步骤。", closed.GetProperty("rejectionReason").GetString());
        }
        using var reopen = await Api.Mutate(owner, HttpMethod.Patch, $"/api/v1/manage/feedback/{id}/status", new { status = "Accepted" });
        await Api.Expect(reopen, HttpStatusCode.Conflict);

        var completedToken = Api.Token();
        var completedReceipt = await Api.SubmitReceipt(anonymous, Api.Draft(software.GetProperty("id").GetString()!), completedToken);
        var completedId = completedReceipt.GetProperty("id").GetString()!;
        using (var complete = await Api.Mutate(owner, HttpMethod.Patch, $"/api/v1/manage/feedback/{completedId}/status", new { status = "Completed" }))
            await Api.Expect(complete, HttpStatusCode.OK);
        using (var closeCompleted = await Api.Receipt(anonymous, completedId, completedToken, close: true))
        {
            await Api.Expect(closeCompleted, HttpStatusCode.OK);
            Assert.Equal("Completed", (await Api.Json(closeCompleted)).GetProperty("status").GetString());
        }
        using var undoCompleted = await Api.Mutate(owner, HttpMethod.Patch, $"/api/v1/manage/feedback/{completedId}/status", new { status = "Accepted" });
        await Api.Expect(undoCompleted, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task DisabledSoftwareRejectsNewFeedbackButKeepsReceiptsAndRetries()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "disabled_owner");
        var software = await Api.CreateSoftware(owner, "禁用软件");
        var softwareId = software.GetProperty("id").GetString()!;
        using var anonymous = app.CreateClient();
        var draft = Api.Draft(softwareId);
        var token = Api.Token();
        var original = await Api.SubmitReceipt(anonymous, draft, token);
        using (var disable = await Api.Mutate(owner, HttpMethod.Patch, $"/api/v1/software/{softwareId}", new { name = "禁用软件", description = "", acceptsFeedback = false }))
            await Api.Expect(disable, HttpStatusCode.OK);
        using (var newSubmission = await Api.Submit(anonymous, Api.Draft(softwareId), Api.Token()))
            await Api.Expect(newSubmission, HttpStatusCode.Forbidden);
        using (var retry = await Api.Submit(anonymous, draft, token))
        {
            await Api.Expect(retry, HttpStatusCode.OK);
            Assert.Equal(original.GetProperty("id").GetString(), (await Api.Json(retry)).GetProperty("id").GetString());
        }
        using var query = await Api.Receipt(anonymous, original.GetProperty("id").GetString()!, token);
        await Api.Expect(query, HttpStatusCode.OK);
    }

    internal static void AssertNoStagedFiles(string dataDirectory)
    {
        var staged = Directory.EnumerateFiles(dataDirectory, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".upload", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(staged);
    }
}
