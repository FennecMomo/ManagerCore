using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ManagerCore.Tests;

public sealed class PlatformGuardTests
{
    [Fact]
    public async Task DefaultSoftwareRateLimitIsTwelvePerMinuteAndOtherSoftwareStillWorks()
    {
        using var app = new TestApp(useDefaultRateLimits: true);
        using var owner = await Api.Register(app, "software_limit");
        var one = await Api.CreateSoftware(owner, "限流软件一");
        var two = await Api.CreateSoftware(owner, "限流软件二");
        using var anonymous = app.CreateClient();
        for (var index = 0; index < 12; index++)
            await Api.SubmitReceipt(anonymous, Api.Draft(one.GetProperty("id").GetString()!), Api.Token());
        using (var limited = await Api.Submit(anonymous, Api.Draft(one.GetProperty("id").GetString()!), Api.Token()))
        {
            await Api.Expect(limited, HttpStatusCode.TooManyRequests);
            Assert.NotNull(limited.Headers.RetryAfter);
        }
        await Api.SubmitReceipt(anonymous, Api.Draft(two.GetProperty("id").GetString()!), Api.Token());
    }

    [Fact]
    public async Task DefaultIpRateLimitAppliesAcrossSixtySoftwareSubmissions()
    {
        using var app = new TestApp(useDefaultRateLimits: true);
        using var owner = await Api.Register(app, "ip_limit");
        var softwareIds = new List<string>();
        for (var index = 0; index < 6; index++)
            softwareIds.Add((await Api.CreateSoftware(owner, $"IP 限流 {index}")).GetProperty("id").GetString()!);
        using var anonymous = app.CreateClient();
        for (var index = 0; index < 60; index++)
            await Api.SubmitReceipt(anonymous, Api.Draft(softwareIds[index % softwareIds.Count]), Api.Token());
        using var limited = await Api.Submit(anonymous, Api.Draft(softwareIds[0]), Api.Token());
        await Api.Expect(limited, HttpStatusCode.TooManyRequests);
        Assert.NotNull(limited.Headers.RetryAfter);
        using var list = await owner.GetAsync("/api/v1/manage/feedback?status=all");
        Assert.Equal(60, (await Api.Json(list)).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task LargeMultipartWithoutReceiptTokenCannotWriteAttachments()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "missing_token");
        var software = await Api.CreateSoftware(owner, "无凭证软件");
        using var anonymous = app.CreateClient();
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(Api.Draft(software.GetProperty("id").GetString()!), new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json"), "metadata");
        form.Add(new ByteArrayContent(new byte[12 * 1024 * 1024]), "files", "large.png");
        using var response = await anonymous.PostAsync("/api/v1/feedback", form);
        await Api.Expect(response, HttpStatusCode.BadRequest);
        FeedbackWorkflowTests.AssertNoStagedFiles(app.DataDirectory);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(app.DataDirectory, "attachments", "ready")));
        using var list = await owner.GetAsync("/api/v1/manage/feedback?status=all");
        Assert.Equal(0, (await Api.Json(list)).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task MultipartMustPutMetadataBeforeAttachments()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "metadata_first");
        var software = await Api.CreateSoftware(owner, "metadata 顺序软件");
        using var anonymous = app.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/feedback");
        request.Headers.Add("X-Feedback-Token", Api.Token());
        var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent([1, 2, 3]), "files", "too-early.txt");
        form.Add(new StringContent(JsonSerializer.Serialize(Api.Draft(software.GetProperty("id").GetString()!), new JsonSerializerOptions(JsonSerializerDefaults.Web))), "metadata");
        request.Content = form;
        using var response = await anonymous.SendAsync(request);
        await Api.Expect(response, HttpStatusCode.BadRequest);
        FeedbackWorkflowTests.AssertNoStagedFiles(app.DataDirectory);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(app.DataDirectory, "attachments", "ready")));
    }

    [Fact]
    public async Task DataDirectoryLeaseBlocksAnotherInstanceBeforeRecoveryTouchesFiles()
    {
        using var first = new TestApp();
        using var client = first.CreateClient();
        using (var ready = await client.GetAsync("/health/ready")) await Api.Expect(ready, HttpStatusCode.OK);
        var pendingMarker = Path.Combine(first.DataDirectory, "attachments", "pending", "live-upload.tmp");
        await File.WriteAllTextAsync(pendingMarker, "第一实例正在写入的附件");
        using (var conflicting = new TestApp(first.DataDirectory))
        {
            var exception = Record.Exception(() => conflicting.CreateClient());
            Assert.NotNull(exception);
            Assert.Contains("另一个 ManagerCore 实例", exception.ToString());
            Assert.True(File.Exists(pendingMarker));
        }
        first.Factory.Dispose();
        var orphan = Path.Combine(first.DataDirectory, "attachments", "ready", Guid.NewGuid().ToString("N") + ".dat");
        await File.WriteAllTextAsync(orphan, "中断提交留下的未引用文件");
        using var restarted = new TestApp(first.DataDirectory);
        using var nextClient = restarted.CreateClient();
        using var health = await nextClient.GetAsync("/health/ready");
        await Api.Expect(health, HttpStatusCode.OK);
        Assert.False(File.Exists(pendingMarker));
        Assert.False(File.Exists(orphan));
    }
}
