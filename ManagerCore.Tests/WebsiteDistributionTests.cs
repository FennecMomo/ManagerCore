using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ManagerCore.Tests;

public sealed class WebsiteDistributionTests
{
    private const string Distribution = "/api/v1/distribution";
    private const string Agent = "/api/v1/agent/publish";
    private static async Task<JsonElement> Create(HttpClient owner, string? website)
    {
        using var response = await owner.PostAsJsonAsync("/api/v1/software", new { name = "网站及安装包", description = "软件资料", acceptsFeedback = false, websiteUrl = website });
        await Api.Expect(response, HttpStatusCode.Created);
        return await Api.Json(response);
    }
    private static async Task<HttpClient> AgentClient(TestApp app, HttpClient owner)
    {
        using var prompt = await owner.PostAsync("/api/v1/browser/agent-publish/prompt", null);
        await Api.Expect(prompt, HttpStatusCode.OK);
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await Api.Json(prompt)).GetProperty("token").GetString());
        return client;
    }
    private static async Task<JsonElement> Detail(HttpClient owner, string id)
    {
        using var response = await owner.GetAsync("/api/v1/software/" + id);
        await Api.Expect(response, HttpStatusCode.OK);
        return await Api.Json(response);
    }
    private static async Task<JsonElement> Market(HttpClient client, string id)
    {
        using var response = await client.GetAsync(Distribution + "/market");
        await Api.Expect(response, HttpStatusCode.OK);
        return Assert.Single((await Api.Json(response)).GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetString() == id).Clone();
    }
    private static async Task<JsonElement> Publish(HttpClient owner, string id, string version, byte[] bytes, string filename = "Original.zip")
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(version), "version");
        form.Add(new ByteArrayContent(bytes), "package", filename);
        using var response = await owner.PostAsync($"{Distribution}/software/{id}/releases", form);
        await Api.Expect(response, HttpStatusCode.Created);
        return await Api.Json(response);
    }
    private static async Task<JsonElement> Link(HttpClient owner, string id, string version, string url, string prefix = Distribution)
    {
        using var response = await owner.PostAsJsonAsync($"{prefix}/software/{id}/links", new { version, url });
        await Api.Expect(response, HttpStatusCode.Created);
        return await Api.Json(response);
    }

    [Theory]
    [InlineData(" http://192.168.3.20:8080 ", "http://192.168.3.20:8080/")]
    [InlineData("https://10.0.0.8:9443/app", "https://10.0.0.8:9443/app")]
    [InlineData("http://[fd00::1]:8081/", "http://[fd00::1]:8081/")]
    public async Task WebsiteCreateAcceptsPrivateAddressesAndAllSoftwareViewsIncludeTheAddress(string input, string expected)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_views");
        using var agent = await AgentClient(app, owner);
        using var anonymous = app.CreateClient();
        var created = await Create(owner, input);
        var id = created.GetProperty("id").GetString()!;
        Assert.Equal(expected, created.GetProperty("websiteUrl").GetString());
        Assert.Equal(expected, (await Detail(owner, id)).GetProperty("websiteUrl").GetString());
        foreach (var (client, path) in new[] { (owner, "/api/v1/software"), (agent, Agent + "/software") })
        {
            using var list = await client.GetAsync(path);
            Assert.Equal(expected, Assert.Single((await Api.Json(list)).GetProperty("items").EnumerateArray()).GetProperty("websiteUrl").GetString());
        }
        var market = await Market(anonymous, id);
        Assert.Equal(expected, market.GetProperty("websiteUrl").GetString());
        Assert.Equal(JsonValueKind.Null, market.GetProperty("package").ValueKind);
        Assert.Equal(JsonValueKind.Null, market.GetProperty("release").ValueKind);
        Assert.False(created.GetProperty("acceptsFeedback").GetBoolean());
    }

    [Fact]
    public async Task PatchPreservesOmittedOrNullWebsiteAndEmptyStringClearsIt()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_patch");
        var id = (await Create(owner, "http://192.168.3.20:8080")).GetProperty("id").GetString()!;
        foreach (var payload in new object[] { new { name = "改名", description = "更新描述", acceptsFeedback = false }, new { name = "改名", description = "更新描述", acceptsFeedback = false, websiteUrl = (string?)null } })
        {
            using var response = await owner.PatchAsJsonAsync("/api/v1/software/" + id, payload);
            await Api.Expect(response, HttpStatusCode.OK);
            var item = await Api.Json(response);
            Assert.Equal("http://192.168.3.20:8080/", item.GetProperty("websiteUrl").GetString());
            Assert.Equal("改名", item.GetProperty("name").GetString());
            Assert.Equal("更新描述", item.GetProperty("description").GetString());
            Assert.False(item.GetProperty("acceptsFeedback").GetBoolean());
        }
        using (var clear = await owner.PatchAsJsonAsync("/api/v1/software/" + id, new { name = "改名", websiteUrl = "" }))
        {
            await Api.Expect(clear, HttpStatusCode.OK);
            Assert.Equal(JsonValueKind.Null, (await Api.Json(clear)).GetProperty("websiteUrl").ValueKind);
        }
        using var changed = await owner.PatchAsJsonAsync("/api/v1/software/" + id, new { name = "改名", websiteUrl = "https://10.0.0.8:9443/app" });
        await Api.Expect(changed, HttpStatusCode.OK);
        Assert.Equal("https://10.0.0.8:9443/app", (await Api.Json(changed)).GetProperty("websiteUrl").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebsitePutIsOwnerScopedAndCanUpdateOrClearWithoutCreatingARelease(bool useAgent)
    {
        using var app = new TestApp();
        using var alice = await Api.Register(app, "website_owner");
        using var bob = await Api.Register(app, "website_other");
        using var aliceAgent = await AgentClient(app, alice);
        using var bobAgent = await AgentClient(app, bob);
        using var anonymous = app.CreateClient();
        var id = (await Create(alice, null)).GetProperty("id").GetString()!;
        var route = useAgent ? $"{Agent}/software/{id}/website" : $"/api/v1/software/{id}/website";
        var correct = useAgent ? aliceAgent : alice; var wrong = useAgent ? bobAgent : bob;
        using (var denied = await anonymous.PutAsJsonAsync(route, new { url = "http://192.168.3.20:5088" })) await Api.Expect(denied, HttpStatusCode.Unauthorized);
        using (var hidden = await wrong.PutAsJsonAsync(route, new { url = "http://192.168.3.20:5088" })) await Api.Expect(hidden, HttpStatusCode.NotFound);
        using (var hidden = await wrong.PutAsync(route, new StringContent("{ invalid", Encoding.UTF8, "application/json"))) await Api.Expect(hidden, HttpStatusCode.NotFound);
        using (var updated = await correct.PutAsJsonAsync(route, new { url = "http://192.168.3.20:5088", ownerId = "ignored" }))
        {
            await Api.Expect(updated, HttpStatusCode.OK);
            Assert.Equal("http://192.168.3.20:5088/", (await Api.Json(updated)).GetProperty("websiteUrl").GetString());
        }
        foreach (var value in new string?[] { null, "" })
        {
            using var clear = await correct.PutAsJsonAsync(route, new { url = value });
            await Api.Expect(clear, HttpStatusCode.OK);
            Assert.Equal(JsonValueKind.Null, (await Api.Json(clear)).GetProperty("websiteUrl").ValueKind);
        }
        using var history = await alice.GetAsync($"{Distribution}/software/{id}/releases");
        Assert.Empty((await Api.Json(history)).GetProperty("items").EnumerateArray());
    }

    [Theory]
    [InlineData("ftp://192.168.3.20/app")]
    [InlineData("/app")]
    [InlineData("192.168.3.20:8080")]
    [InlineData("http://")]
    [InlineData("http://intranet/a\nb")]
    public async Task InvalidWebsiteDoesNotCreateOrModifySoftware(string value)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_invalid");
        using (var invalid = await owner.PostAsJsonAsync("/api/v1/software", new { name = "无效", websiteUrl = value })) await Api.Expect(invalid, HttpStatusCode.BadRequest);
        var id = (await Create(owner, "http://intranet:8080")).GetProperty("id").GetString()!;
        using (var invalid = await owner.PatchAsJsonAsync("/api/v1/software/" + id, new { name = "不能改名", websiteUrl = value })) await Api.Expect(invalid, HttpStatusCode.BadRequest);
        using (var invalid = await owner.PutAsJsonAsync($"/api/v1/software/{id}/website", new { url = value })) await Api.Expect(invalid, HttpStatusCode.BadRequest);
        var detail = await Detail(owner, id);
        Assert.Equal("网站及安装包", detail.GetProperty("name").GetString());
        Assert.Equal("http://intranet:8080/", detail.GetProperty("websiteUrl").GetString());
    }

    [Fact]
    public async Task AgentCreateIncludesWebsiteButStableKeyReuseKeepsTheExistingAddress()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_agent_create");
        using var agent = await AgentClient(app, owner);
        using var created = await agent.PostAsJsonAsync(Agent + "/software", new { softwareKey = "com.test.website", name = "站点", websiteUrl = "http://192.168.3.20:8080" });
        await Api.Expect(created, HttpStatusCode.Created);
        var item = await Api.Json(created);
        Assert.Equal("http://192.168.3.20:8080/", item.GetProperty("websiteUrl").GetString());
        Assert.True(item.GetProperty("isListed").GetBoolean());
        using var anonymous = app.CreateClient();
        Assert.Equal("http://192.168.3.20:8080/", (await Market(anonymous, item.GetProperty("id").GetString()!)).GetProperty("websiteUrl").GetString());
        using var reused = await agent.PostAsJsonAsync(Agent + "/software", new { softwareKey = "com.test.website", name = "不覆盖", websiteUrl = "http://10.0.0.8:9000" });
        await Api.Expect(reused, HttpStatusCode.OK);
        var existing = await Api.Json(reused);
        Assert.Equal(item.GetProperty("id").GetString(), existing.GetProperty("id").GetString());
        Assert.Equal("站点", existing.GetProperty("name").GetString());
        Assert.Equal(item.GetProperty("websiteUrl").GetString(), existing.GetProperty("websiteUrl").GetString());
    }

    [Fact]
    public async Task PublishingWebsiteListsPrivateAgentSoftwareAndClearingDoesNotUnlistIt()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_publish_only");
        using var agent = await AgentClient(app, owner);
        using var anonymous = app.CreateClient();
        using var created = await agent.PostAsJsonAsync(Agent + "/software", new { softwareKey = "com.test.website.only", name = "纯网站" });
        await Api.Expect(created, HttpStatusCode.Created);
        var software = await Api.Json(created);
        var id = software.GetProperty("id").GetString()!;
        Assert.False(software.GetProperty("isListed").GetBoolean());
        using (var before = await anonymous.GetAsync(Distribution + "/market"))
            Assert.DoesNotContain((await Api.Json(before)).GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetString() == id);
        using (var publish = await agent.PutAsJsonAsync($"{Agent}/software/{id}/website", new { url = "http://192.168.3.20:8080" }))
        {
            await Api.Expect(publish, HttpStatusCode.OK);
            Assert.True((await Api.Json(publish)).GetProperty("isListed").GetBoolean());
        }
        var visible = await Market(anonymous, id);
        Assert.Equal("http://192.168.3.20:8080/", visible.GetProperty("websiteUrl").GetString());
        Assert.Equal(JsonValueKind.Null, visible.GetProperty("release").ValueKind);
        Assert.Equal(JsonValueKind.Null, visible.GetProperty("package").ValueKind);
        using (var clear = await agent.PutAsJsonAsync($"{Agent}/software/{id}/website", new { url = (string?)null }))
        {
            await Api.Expect(clear, HttpStatusCode.OK);
            Assert.True((await Api.Json(clear)).GetProperty("isListed").GetBoolean());
        }
        Assert.Equal(JsonValueKind.Null, (await Market(anonymous, id)).GetProperty("websiteUrl").ValueKind);
        using var other = await agent.PostAsJsonAsync(Agent + "/software", new { softwareKey = "com.test.website.patch", name = "PATCH网站" });
        await Api.Expect(other, HttpStatusCode.Created);
        var otherId = (await Api.Json(other)).GetProperty("id").GetString()!;
        using var patch = await owner.PatchAsJsonAsync("/api/v1/software/" + otherId, new { name = "PATCH网站", websiteUrl = "http://10.0.0.8:9000" });
        await Api.Expect(patch, HttpStatusCode.OK);
        Assert.True((await Api.Json(patch)).GetProperty("isListed").GetBoolean());
        Assert.Equal("http://10.0.0.8:9000/", (await Market(anonymous, otherId)).GetProperty("websiteUrl").GetString());
    }

    [Fact]
    public async Task MarketKeepsNewestNumericPackageAndIndependentWebsiteAlongsideLinkReleases()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_coexist");
        using var agent = await AgentClient(app, owner);
        using var anonymous = app.CreateClient();
        var id = (await Create(owner, null)).GetProperty("id").GetString()!;
        var newestPackage = await Publish(owner, id, "1.10.0", [1, 2, 3]);
        await Publish(owner, id, "1.9.0", [4, 5, 6]);
        await Link(owner, id, "2.0.0", "http://192.168.3.20:8080");
        Assert.Equal("http://192.168.3.20:8080/", (await Detail(owner, id)).GetProperty("websiteUrl").GetString());
        await Link(agent, id, "0.9.0", "http://10.0.0.8:9000", Agent);
        var market = await Market(anonymous, id);
        Assert.Equal("2.0.0", market.GetProperty("release").GetProperty("version").GetString());
        Assert.Equal("link", market.GetProperty("release").GetProperty("kind").GetString());
        Assert.Equal("1.10.0", market.GetProperty("package").GetProperty("version").GetString());
        Assert.Equal(newestPackage.GetProperty("id").GetString(), market.GetProperty("package").GetProperty("id").GetString());
        Assert.Equal("http://10.0.0.8:9000/", market.GetProperty("websiteUrl").GetString());
        using (var edit = await owner.PutAsJsonAsync($"/api/v1/software/{id}/website", new { url = "http://192.168.3.30:8000" })) await Api.Expect(edit, HttpStatusCode.OK);
        using var history = await owner.GetAsync($"{Distribution}/software/{id}/releases");
        var releases = (await Api.Json(history)).GetProperty("items");
        Assert.Equal(4, releases.GetArrayLength());
        Assert.Contains(releases.EnumerateArray(), x => x.GetProperty("version").GetString() == "2.0.0" && x.GetProperty("url").GetString() == "http://192.168.3.20:8080/");
        Assert.Equal("http://192.168.3.30:8000/", (await Market(anonymous, id)).GetProperty("websiteUrl").GetString());
    }

    [Theory]
    [InlineData("另存应用", "另存应用.zip")]
    [InlineData("CustomName.ZIP", "CustomName.ZIP")]
    public async Task SaveAsChangesOnlyAttachmentNameAndPreservesBytesEtagRangeAndMetadata(string selected, string expected)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_saveas");
        using var anonymous = app.CreateClient();
        var id = (await Create(owner, null)).GetProperty("id").GetString()!;
        var bytes = Encoding.UTF8.GetBytes("exact original package content");
        var release = await Publish(owner, id, "1.0.0", bytes);
        var url = $"{Distribution}/releases/{release.GetProperty("id").GetString()}/download";
        using var original = await anonymous.GetAsync(url);
        await Api.Expect(original, HttpStatusCode.OK);
        var renamedUrl = url + "?fileName=" + Uri.EscapeDataString(selected);
        using var renamed = await anonymous.GetAsync(renamedUrl);
        await Api.Expect(renamed, HttpStatusCode.OK);
        Assert.Equal(bytes, await renamed.Content.ReadAsByteArrayAsync());
        Assert.Equal(original.Headers.ETag, renamed.Headers.ETag);
        Assert.Equal("attachment", renamed.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(expected, renamed.Content.Headers.ContentDisposition?.FileNameStar ?? renamed.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal(release.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(await renamed.Content.ReadAsByteArrayAsync())).ToLowerInvariant());
        using var range = new HttpRequestMessage(HttpMethod.Get, renamedUrl);
        range.Headers.Range = new RangeHeaderValue(2, 7);
        using var partial = await anonymous.SendAsync(range);
        await Api.Expect(partial, HttpStatusCode.PartialContent);
        Assert.Equal(bytes[2..8], await partial.Content.ReadAsByteArrayAsync());
        Assert.Equal(original.Headers.ETag, partial.Headers.ETag);
        using var history = await owner.GetAsync($"{Distribution}/software/{id}/releases");
        Assert.Equal("Original.zip", Assert.Single((await Api.Json(history)).GetProperty("items").EnumerateArray()).GetProperty("fileName").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../app.zip")]
    [InlineData("C:\\app.zip")]
    [InlineData("dir/app.zip")]
    [InlineData("bad?.zip")]
    [InlineData("app.exe")]
    [InlineData("\rapp.zip")]
    public async Task SaveAsRejectsInvalidOrMismatchedNames(string selected)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_bad_saveas");
        using var anonymous = app.CreateClient();
        var id = (await Create(owner, null)).GetProperty("id").GetString()!;
        var release = await Publish(owner, id, "1.0.0", [1, 2, 3]);
        using var invalid = await anonymous.GetAsync($"{Distribution}/releases/{release.GetProperty("id").GetString()}/download?fileName=" + Uri.EscapeDataString(selected));
        await Api.Expect(invalid, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SaveAsLengthLimitIncludesAutomaticallyAppendedExtensionAndLinksRejectRename()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_filename_limit");
        using var anonymous = app.CreateClient();
        var id = (await Create(owner, null)).GetProperty("id").GetString()!;
        var release = await Publish(owner, id, "1.0.0", [1, 2, 3]);
        var packageUrl = $"{Distribution}/releases/{release.GetProperty("id").GetString()}/download?fileName=";
        using (var boundary = await anonymous.GetAsync(packageUrl + new string('a', 176))) await Api.Expect(boundary, HttpStatusCode.OK);
        foreach (var selected in new[] { new string('a', 177), new string('a', 177) + ".zip" })
        {
            using var tooLong = await anonymous.GetAsync(packageUrl + selected);
            await Api.Expect(tooLong, HttpStatusCode.BadRequest);
        }
        var link = await Link(owner, id, "2.0.0", "http://192.168.3.20:8080");
        var linkUrl = $"{Distribution}/releases/{link.GetProperty("id").GetString()}/download";
        using (var original = await anonymous.GetAsync(linkUrl))
        {
            await Api.Expect(original, HttpStatusCode.Redirect);
            Assert.Equal("http://192.168.3.20:8080/", original.Headers.Location?.AbsoluteUri);
        }
        using var invalid = await anonymous.GetAsync(linkUrl + "?fileName=app.zip");
        await Api.Expect(invalid, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task MigrationBackfillsLatestPublishedLinkOnceAndKeepsItsExistingPackage()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "website_legacy");
        var id = (await Create(owner, null)).GetProperty("id").GetString()!;
        var package = await Publish(owner, id, "1.0.0", [1, 2, 3]);
        var higherVersion = await Link(owner, id, "9.0.0", "http://192.168.3.20:9000");
        var lastPublished = await Link(owner, id, "2.0.0", "http://192.168.3.20:2000");
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            (await db.Releases.SingleAsync(x => x.Id == higherVersion.GetProperty("id").GetGuid())).PublishedUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            (await db.Releases.SingleAsync(x => x.Id == lastPublished.GetProperty("id").GetGuid())).PublishedUtc = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            await db.SaveChangesAsync();
        }
        app.Factory.Dispose();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseSqlite("Data Source=" + Path.Combine(app.DataDirectory, "managercore.db")).Options;
        await using (var db = new PlatformDbContext(options))
        {
            var previous = db.Database.GetMigrations().Last(x => !x.EndsWith("_AddSoftwareWebsite", StringComparison.Ordinal));
            await db.GetService<IMigrator>().MigrateAsync(previous);
        }
        using var restarted = new TestApp(app.DataDirectory);
        using var client = restarted.CreateClient();
        var market = await Market(client, id);
        Assert.Equal("http://192.168.3.20:2000/", market.GetProperty("websiteUrl").GetString());
        Assert.Equal("9.0.0", market.GetProperty("release").GetProperty("version").GetString());
        Assert.Equal(package.GetProperty("id").GetString(), market.GetProperty("package").GetProperty("id").GetString());
        using (var login = await client.PostAsJsonAsync("/api/v1/account/login", new { username = "website_legacy", password = Api.Password })) await Api.Expect(login, HttpStatusCode.OK);
        using (var clear = await client.PutAsJsonAsync($"/api/v1/software/{id}/website", new { url = (string?)null })) await Api.Expect(clear, HttpStatusCode.OK);
        restarted.Factory.Dispose();
        using var again = new TestApp(app.DataDirectory);
        using var anonymous = again.CreateClient();
        Assert.Equal(JsonValueKind.Null, (await Market(anonymous, id)).GetProperty("websiteUrl").ValueKind);
    }
}
