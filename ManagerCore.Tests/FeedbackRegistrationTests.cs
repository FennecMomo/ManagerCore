using System.Net;
using System.Text;
using System.Text.Json;
using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace ManagerCore.Tests;

public sealed class FeedbackRegistrationTests
{
    [Fact]
    public async Task AutoProjectPublishesWithoutChangingIdentityAndGrantSurvivesRestart()
    {
        using var app = new TestApp(); using var owner = await Api.Register(app, "auto_publish");
        var grant = await Grant(owner); var id = grant.GetProperty("softwareId").GetString()!; using var client = Client(app, grant);
        var draft = Api.Draft(id); var token = Api.Token(); var receipt = await Api.SubmitReceipt(client, draft, token);
        using var csrf = await owner.GetAsync("/api/v1/account/csrf");
        using var form = new MultipartFormDataContent(); form.Add(new StringContent("1.0.0"), "version"); form.Add(new ByteArrayContent([1, 2, 3]), "package", "app.zip");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/distribution/software/{id}/releases") { Content = form };
        request.Headers.Add("X-CSRF-Token", (await Api.Json(csrf)).GetProperty("token").GetString());
        using (var publish = await owner.SendAsync(request)) await Api.Expect(publish, HttpStatusCode.Created);
        using (var market = await owner.GetAsync("/api/v1/distribution/market")) Assert.Equal(id, Assert.Single((await Api.Json(market)).GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        await Api.SubmitReceipt(client, Api.Draft(id), Api.Token());
        using (var pause = await Api.Mutate(owner, HttpMethod.Patch, "/api/v1/software/" + id, new { name = "暂停接收", acceptsFeedback = false })) await Api.Expect(pause, HttpStatusCode.OK);
        using (var denied = await Api.Submit(client, Api.Draft(id), Api.Token())) await Api.Expect(denied, HttpStatusCode.Forbidden);
        using (var retry = await Api.Submit(client, draft, token)) await Api.Expect(retry, HttpStatusCode.OK);
        app.Factory.Dispose();
        using var restarted = new TestApp(app.DataDirectory); using var reconnected = Client(restarted, grant);
        using (var retry = await Api.Submit(reconnected, draft, token)) await Api.Expect(retry, HttpStatusCode.OK);
        using var close = await Api.Receipt(reconnected, receipt.GetProperty("id").GetString()!, token, close: true); await Api.Expect(close, HttpStatusCode.OK);
    }

    [Fact]
    public async Task RegistrationIssuanceRequiresAuthenticationAndCsrf()
    {
        using var app = new TestApp(); using var anonymous = app.CreateClient();
        using (var denied = await Api.Mutate(anonymous, HttpMethod.Post, "/api/v1/software/feedback-registration", new { softwareKey = "com.test.app", name = "test" })) await Api.Expect(denied, HttpStatusCode.Unauthorized);
        using var owner = await Api.Register(app, "auto_csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/software/feedback-registration") { Content = System.Net.Http.Json.JsonContent.Create(new { softwareKey = "com.test.app", name = "test" }) };
        using var response = await owner.SendAsync(request); await Api.Expect(response, HttpStatusCode.BadRequest);
        Assert.Empty(await Software(owner));
    }

    private static async Task<JsonElement> Grant(HttpClient owner, string key = "com.test.app", string name = "未发布项目", string? softwareId = null)
    {
        using var response = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/software/feedback-registration", new { softwareKey = key, name, softwareId });
        await Api.Expect(response, HttpStatusCode.OK);
        return await Api.Json(response);
    }
    private static HttpClient Client(TestApp app, JsonElement grant)
    {
        var client = app.CreateClient(); client.DefaultRequestHeaders.Add("X-Software-Registration", grant.GetProperty("registrationToken").GetString()); return client;
    }
    private static async Task<JsonElement[]> Software(HttpClient owner)
    {
        using var response = await owner.GetAsync("/api/v1/software"); return (await Api.Json(response)).GetProperty("items").EnumerateArray().ToArray();
    }

    [Fact]
    public async Task FirstValidFeedbackCreatesUnlistedSoftwareAndLaterSubmissionsReuseIt()
    {
        using var app = new TestApp(); using var owner = await Api.Register(app, "auto_owner");
        var grant = await Grant(owner); Assert.Empty(await Software(owner));
        using var client = Client(app, grant); var id = grant.GetProperty("softwareId").GetString()!;
        var draft = Api.Draft(id); var token = Api.Token();
        var receipt = await Api.SubmitReceipt(client, draft, token, new Upload("note.txt", Encoding.UTF8.GetBytes("附件")));
        var software = Assert.Single(await Software(owner)); Assert.Equal(id, software.GetProperty("id").GetString()); Assert.False(software.GetProperty("isListed").GetBoolean());
        using (var market = await owner.GetAsync("/api/v1/distribution/market")) Assert.Empty((await Api.Json(market)).GetProperty("items").EnumerateArray());
        using (var detail = await owner.GetAsync("/api/v1/manage/feedback/" + receipt.GetProperty("id").GetString()))
        {
            var body = await Api.Json(detail); Assert.Equal("auto", body.GetProperty("source").GetString());
            using var file = await owner.GetAsync(body.GetProperty("attachments")[0].GetProperty("url").GetString());
            Assert.Equal("附件", await file.Content.ReadAsStringAsync());
        }
        var refreshed = await Grant(owner, "COM.TEST.APP", "新名称不会新建"); Assert.Equal(id, refreshed.GetProperty("softwareId").GetString());
        using var renewed = Client(app, refreshed);
        using (var retry = await Api.Submit(renewed, draft, token, new Upload("note.txt", Encoding.UTF8.GetBytes("附件")))) await Api.Expect(retry, HttpStatusCode.OK);
        await Api.SubmitReceipt(renewed, Api.Draft(id), Api.Token()); Assert.Single(await Software(owner));
        using var list = await owner.GetAsync("/api/v1/manage/feedback?status=all&source=auto&query=复现步骤");
        Assert.Equal(2, (await Api.Json(list)).GetProperty("total").GetInt32());
        using var status = await Api.Mutate(owner, HttpMethod.Patch, "/api/v1/manage/feedback/" + receipt.GetProperty("id").GetString() + "/status", new { status = "Completed" });
        await Api.Expect(status, HttpStatusCode.OK);
        using var all = await owner.GetAsync("/api/v1/manage/feedback?status=all"); Assert.Equal(2, (await Api.Json(all)).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task ConcurrentFirstSubmissionAndDistinctFeedbackCreateOneProject()
    {
        using var app = new TestApp(); using var owner = await Api.Register(app, "auto_concurrent");
        var grant = await Grant(owner); using var client = Client(app, grant); var id = grant.GetProperty("softwareId").GetString()!;
        var draft = Api.Draft(id); var token = Api.Token(); var upload = new Upload("same.txt", [1, 2, 3]);
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Api.Submit(client, draft, token, upload)));
        try { Assert.Single(replies, x => x.StatusCode == HttpStatusCode.Created); Assert.Equal(5, replies.Count(x => x.StatusCode == HttpStatusCode.OK)); }
        finally { foreach (var response in replies) response.Dispose(); }
        var second = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Api.SubmitReceipt(client, Api.Draft(id), Api.Token())));
        Assert.Single(await Software(owner));
        using var list = await owner.GetAsync("/api/v1/manage/feedback?status=all"); Assert.Equal(4, (await Api.Json(list)).GetProperty("total").GetInt32());
        using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseSqlite("Data Source=" + Path.Combine(app.DataDirectory, "managercore.db")).Options);
        Assert.Single(await db.Attachments.ToArrayAsync());
    }

    [Fact]
    public async Task InvalidSubmissionNeverCreatesAProjectAndPublicIdCannotBypassGrant()
    {
        using var app = new TestApp(); using var owner = await Api.Register(app, "auto_invalid");
        var grant = await Grant(owner); using var client = Client(app, grant); var id = grant.GetProperty("softwareId").GetString()!;
        using (var invalid = await Api.Submit(client, Api.Draft(id) with { Body = "" }, Api.Token())) await Api.Expect(invalid, HttpStatusCode.BadRequest);
        using (var invalid = await Api.Submit(client, Api.Draft(id), Api.Token(), new Upload("bad.exe", [1]))) await Api.Expect(invalid, HttpStatusCode.BadRequest);
        Assert.Empty(await Software(owner));
        using var noGrant = app.CreateClient();
        using (var invalid = await Api.Submit(noGrant, Api.Draft(id), Api.Token())) await Api.Expect(invalid, HttpStatusCode.NotFound);
        await Api.SubmitReceipt(client, Api.Draft(id), Api.Token());
        using (var invalid = await Api.Submit(noGrant, Api.Draft(id), Api.Token())) await Api.Expect(invalid, HttpStatusCode.NotFound);
        using var tampered = app.CreateClient(); tampered.DefaultRequestHeaders.Add("X-Software-Registration", grant.GetProperty("registrationToken").GetString() + "tampered");
        using var tamper = await Api.Submit(tampered, Api.Draft(id), Api.Token()); await Api.Expect(tamper, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SameKeyDifferentOwnersAreIsolatedIncludingAttachmentsAndStatus()
    {
        using var app = new TestApp(); using var a = await Api.Register(app, "auto_alice"); using var b = await Api.Register(app, "auto_bob");
        var ga = await Grant(a); var gb = await Grant(b); var id = ga.GetProperty("softwareId").GetString()!;
        Assert.NotEqual(id, gb.GetProperty("softwareId").GetString());
        using var ca = Client(app, ga); using var cb = Client(app, gb);
        var receipt = await Api.SubmitReceipt(ca, Api.Draft(id), Api.Token(), new Upload("private.txt", [1, 2]));
        using (var denied = await Api.Submit(cb, Api.Draft(id), Api.Token())) await Api.Expect(denied, HttpStatusCode.NotFound);
        using (var denied = await Api.Mutate(b, HttpMethod.Post, "/api/v1/software/feedback-registration", new { softwareKey = "com.test.app", name = "抢占", softwareId = id })) await Api.Expect(denied, HttpStatusCode.NotFound);
        var route = "/api/v1/manage/feedback/" + receipt.GetProperty("id").GetString();
        using var detail = await a.GetAsync(route); var attachment = (await Api.Json(detail)).GetProperty("attachments")[0].GetProperty("url").GetString();
        foreach (var path in new[] { route, attachment!, "/api/v1/manage/feedback?softwareId=" + id }) { using var denied = await b.GetAsync(path); await Api.Expect(denied, HttpStatusCode.NotFound); }
        using var status = await Api.Mutate(b, HttpMethod.Patch, route + "/status", new { status = "Completed" }); await Api.Expect(status, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ExistingSoftwareCanBeBoundWithoutDuplicatingOrBreakingLegacyClients()
    {
        using var app = new TestApp(); using var owner = await Api.Register(app, "auto_existing"); using var oldClient = app.CreateClient();
        var software = await Api.CreateSoftware(owner, "已登记软件"); var id = software.GetProperty("id").GetString()!;
        var draft = Api.Draft(id); var token = Api.Token(); await Api.SubmitReceipt(oldClient, draft, token);
        var grant = await Grant(owner, softwareId: id); using var client = Client(app, grant);
        await Api.SubmitReceipt(client, Api.Draft(id), Api.Token());
        Assert.Single(await Software(owner)); Assert.Equal(id, (await Grant(owner)).GetProperty("softwareId").GetString());
        using var retry = await Api.Submit(oldClient, draft, token); await Api.Expect(retry, HttpStatusCode.OK);
        using var filtered = await owner.GetAsync("/api/v1/manage/feedback?status=all&source=api"); Assert.Equal(1, (await Api.Json(filtered)).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task OldSchemaUpgradePreservesHistoryVisibilityAndIdempotentRetries()
    {
        using var app = new TestApp(); using var owner = await Api.Register(app, "auto_upgrade"); using var anonymous = app.CreateClient();
        var id = (await Api.CreateSoftware(owner, "旧版软件")).GetProperty("id").GetString()!;
        var draft = Api.Draft(id); var token = Api.Token(); var receipt = await Api.SubmitReceipt(anonymous, draft, token);
        app.Factory.Dispose();
        await using (var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseSqlite("Data Source=" + Path.Combine(app.DataDirectory, "managercore.db")).Options))
            await db.GetService<IMigrator>().MigrateAsync("20261012094803_AddSoftwareReleases");
        using var restarted = new TestApp(app.DataDirectory); using var client = restarted.CreateClient();
        using (var login = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/login", new { username = "auto_upgrade", password = Api.Password })) await Api.Expect(login, HttpStatusCode.OK);
        Assert.True(Assert.Single(await Software(client)).GetProperty("isListed").GetBoolean());
        using var detail = await client.GetAsync("/api/v1/manage/feedback/" + receipt.GetProperty("id").GetString()); Assert.Equal("api", (await Api.Json(detail)).GetProperty("source").GetString());
        using var retry = await Api.Submit(client, draft, token); await Api.Expect(retry, HttpStatusCode.OK);
    }
}
