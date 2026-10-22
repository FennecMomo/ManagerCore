using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ManagerCore.Tests;

public sealed class DistributionTests
{
    private const string Prefix = "/api/v1/distribution";
    [Fact]
    public async Task OversizedAndTruncatedRequestsFailWithoutLeavingFiles()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "broken_upload");
        var id = (await Api.CreateSoftware(owner, "异常上传")).GetProperty("id").GetString()!;
        using var csrf = await owner.GetAsync("/api/v1/account/csrf");
        var token = (await Api.Json(csrf)).GetProperty("token").GetString();
        using var oversized = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/software/{id}/releases") { Content = new StringContent("") };
        oversized.Content.Headers.ContentLength = 1024L * 1024 * 1024 + 65537;
        oversized.Headers.Add("X-CSRF-Token", token);
        using (var response = await owner.SendAsync(oversized)) await Api.Expect(response, HttpStatusCode.RequestEntityTooLarge);
        using var truncated = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/software/{id}/releases")
        {
            Content = new StringContent("--cut\r\nContent-Disposition: form-data; name=\"version\"\r\n\r\n1.0.0\r\n--cut\r\nContent-Disposition: form-data; name=\"package\"; filename=\"app.zip\"\r\n\r\npartial")
        };
        truncated.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=cut");
        truncated.Headers.Add("X-CSRF-Token", token);
        using (var response = await owner.SendAsync(truncated)) await Api.Expect(response, HttpStatusCode.BadRequest);
        Assert.Empty(Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")));
    }

    private static async Task<HttpResponseMessage> Publish(HttpClient client, string id, string version, byte[]? bytes = null, string name = "安装包.zip", bool csrf = true, bool extra = false)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(version), "version");
        form.Add(new ByteArrayContent(bytes ?? Encoding.UTF8.GetBytes("test package")), "package", name);
        if (extra) form.Add(new StringContent("unexpected"), "extra");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/software/{id}/releases") { Content = form };
        if (csrf)
        {
            using var response = await client.GetAsync("/api/v1/account/csrf");
            request.Headers.Add("X-CSRF-Token", (await Api.Json(response)).GetProperty("token").GetString());
        }
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task MarketSharesApplicationsButOnlyOwnerCanPublishAndHistorySurvivesRestart()
    {
        using var app = new TestApp();
        using var alice = await Api.Register(app, "market_alice");
        using var bob = await Api.Register(app, "market_bob");
        using var anonymous = app.CreateClient();
        var a = (await Api.CreateSoftware(alice, "共享应用")).GetProperty("id").GetString()!;
        var b = (await Api.CreateSoftware(bob, "未发布应用")).GetProperty("id").GetString()!;
        using (var forbidden = await Publish(bob, a, "1.0.0")) await Api.Expect(forbidden, HttpStatusCode.NotFound);
        using (var forbidden = await bob.GetAsync($"{Prefix}/software/{a}/releases")) await Api.Expect(forbidden, HttpStatusCode.NotFound);
        using (var publishedWithoutCsrf = await Publish(alice, a, "1.0.0", csrf: false)) await Api.Expect(publishedWithoutCsrf, HttpStatusCode.Created);
        using (var catalog = await anonymous.GetAsync($"{Prefix}/market")) await Api.Expect(catalog, HttpStatusCode.OK);
        using (var published = await Publish(alice, a, "1.10.0")) await Api.Expect(published, HttpStatusCode.Created);
        using (var older = await Publish(alice, a, "1.9.0")) await Api.Expect(older, HttpStatusCode.Created);
        using (var market = await bob.GetAsync($"{Prefix}/market"))
        {
            var items = (await Api.Json(market)).GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(2, items.Length);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, items.Single(x => x.GetProperty("id").GetString() == b).GetProperty("release").ValueKind);
            var release = items.Single(x => x.GetProperty("id").GetString() == a).GetProperty("release");
            Assert.Equal("1.10.0", release.GetProperty("version").GetString());
            Assert.EndsWith("Z", release.GetProperty("publishedUtc").GetString());
            var url = release.GetProperty("downloadUrl").GetString()!;
            using (var publicDownload = await anonymous.GetAsync(url)) await Api.Expect(publicDownload, HttpStatusCode.OK);
            using var download = await bob.GetAsync(url);
            await Api.Expect(download, HttpStatusCode.OK);
            var bytes = await download.Content.ReadAsByteArrayAsync();
            Assert.Equal("test package", Encoding.UTF8.GetString(bytes));
            Assert.Equal(release.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
            using var range = new HttpRequestMessage(HttpMethod.Get, url);
            range.Headers.Range = new RangeHeaderValue(0, 3);
            using var partial = await anonymous.SendAsync(range);
            await Api.Expect(partial, HttpStatusCode.PartialContent);
            Assert.Equal("test", await partial.Content.ReadAsStringAsync());
        }
        app.Factory.Dispose();
        using var restarted = new TestApp(app.DataDirectory);
        using var client = restarted.CreateClient();
        using (var login = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/login", new { username = "market_alice", password = Api.Password })) await Api.Expect(login, HttpStatusCode.OK);
        using var history = await client.GetAsync($"{Prefix}/software/{a}/releases");
        Assert.Equal(3, (await Api.Json(history)).GetProperty("items").GetArrayLength());
        Assert.Equal(3, Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")).Length);
    }

    [Fact]
    public async Task AnonymousMarketHidesUnlistedProjectsAndPublicDownloadsKeepPrivateApisProtected()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "public_catalog");
        using var anonymous = app.CreateClient();
        var listedId = (await Api.CreateSoftware(owner, "公开分发软件")).GetProperty("id").GetString()!;
        using (var older = await Publish(owner, listedId, "1.0.0")) await Api.Expect(older, HttpStatusCode.Created);
        using (var latest = await Publish(owner, listedId, "2.0.0")) await Api.Expect(latest, HttpStatusCode.Created);

        using var registration = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/software/feedback-registration",
            new { softwareKey = "com.test.private.catalog", name = "内部反馈项目" });
        await Api.Expect(registration, HttpStatusCode.OK);
        var grant = await Api.Json(registration);
        var privateId = grant.GetProperty("softwareId").GetString()!;
        using var feedbackClient = app.CreateClient();
        feedbackClient.DefaultRequestHeaders.Add("X-Software-Registration", grant.GetProperty("registrationToken").GetString());
        var receipt = await Api.SubmitReceipt(feedbackClient, Api.Draft(privateId), Api.Token(), new Upload("private.txt", [1, 2, 3]));
        var receiptId = receipt.GetProperty("id").GetString()!;
        using var privateDetail = await owner.GetAsync($"/api/v1/manage/feedback/{receiptId}");
        var attachmentUrl = (await Api.Json(privateDetail)).GetProperty("attachments")[0].GetProperty("url").GetString()!;

        using (var catalog = await anonymous.GetAsync($"{Prefix}/market"))
        {
            await Api.Expect(catalog, HttpStatusCode.OK);
            var body = await Api.Json(catalog);
            var listed = Assert.Single(body.GetProperty("items").EnumerateArray());
            Assert.Equal(listedId, listed.GetProperty("id").GetString());
            Assert.Equal("2.0.0", listed.GetProperty("release").GetProperty("version").GetString());
            var json = body.GetRawText();
            Assert.DoesNotContain(privateId, json);
            Assert.DoesNotContain("内部反馈项目", json);
            Assert.DoesNotContain("registrationToken", json);
            Assert.DoesNotContain("ownerId", json);
        }
        using (var history = await owner.GetAsync($"{Prefix}/software/{listedId}/releases"))
        {
            var releases = (await Api.Json(history)).GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(2, releases.Length);
            foreach (var release in releases)
            {
                using var download = await anonymous.GetAsync(release.GetProperty("downloadUrl").GetString());
                await Api.Expect(download, HttpStatusCode.OK);
                Assert.Equal("test package", await download.Content.ReadAsStringAsync());
            }
        }
        foreach (var path in new[]
        {
            "/api/v1/account/me", "/api/v1/software", $"/api/v1/software/{privateId}",
            "/api/v1/manage/feedback", "/api/v1/manage/feedback/stats", $"/api/v1/manage/feedback/{receiptId}", attachmentUrl,
            $"{Prefix}/software/{listedId}/releases", $"{Prefix}/software/{privateId}/releases"
        })
        {
            using var denied = await anonymous.GetAsync(path);
            await Api.Expect(denied, HttpStatusCode.Unauthorized);
        }
        using var deniedUpload = await Publish(anonymous, listedId, "3.0.0");
        await Api.Expect(deniedUpload, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UnlistedReleaseIsHiddenFromAnonymousAndOtherPublishersButOwnerCanDownload()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "unlisted_release");
        using var other = await Api.Register(app, "unlisted_other");
        using var anonymous = app.CreateClient();
        var id = (await Api.CreateSoftware(owner, "已下架安装包")).GetProperty("id").GetString()!;
        using (var published = await Publish(owner, id, "1.0.0")) await Api.Expect(published, HttpStatusCode.Created);
        using var history = await owner.GetAsync($"{Prefix}/software/{id}/releases");
        var url = (await Api.Json(history)).GetProperty("items")[0].GetProperty("downloadUrl").GetString()!;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var softwareId = Guid.Parse(id);
            var software = await db.Software.SingleAsync(x => x.Id == softwareId);
            software.IsListed = false;
            await db.SaveChangesAsync();
        }
        using (var market = await anonymous.GetAsync($"{Prefix}/market"))
        {
            await Api.Expect(market, HttpStatusCode.OK);
            Assert.Empty((await Api.Json(market)).GetProperty("items").EnumerateArray());
        }
        using (var hidden = await anonymous.GetAsync(url)) await Api.Expect(hidden, HttpStatusCode.NotFound);
        using (var hidden = await other.GetAsync(url)) await Api.Expect(hidden, HttpStatusCode.NotFound);
        using var ownDownload = await owner.GetAsync(url);
        await Api.Expect(ownDownload, HttpStatusCode.OK);
        Assert.Equal("test package", await ownDownload.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("oops", "app.zip", false, false)]
    [InlineData("1.0.0", "app.html", false, false)]
    [InlineData("1.0.0", "../app.zip", false, false)]
    [InlineData("1.0.0", "app.zip", true, false)]
    [InlineData("1.0.0", "app.zip", false, true)]
    public async Task InvalidUploadsLeaveNoPackage(string version, string fileName, bool empty, bool extra)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "upload_validation");
        var id = (await Api.CreateSoftware(owner, "上传检查")).GetProperty("id").GetString()!;
        using var invalid = await Publish(owner, id, version, empty ? [] : null, fileName, extra: extra);
        await Api.Expect(invalid, HttpStatusCode.BadRequest);
        Assert.Empty(Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")));
    }

    [Fact]
    public async Task ConcurrentSameVersionOnlyPublishesOnePackageAndCleansOrphansOnRestart()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "concurrent_release");
        var id = (await Api.CreateSoftware(owner, "并发上传")).GetProperty("id").GetString()!;
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Publish(owner, id, "01.2.0.0")));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Created);
            Assert.Equal(3, responses.Count(x => x.StatusCode == HttpStatusCode.Conflict));
        }
        finally { foreach (var response in responses) response.Dispose(); }
        using (var normalized = await Publish(owner, id, "1.2.0")) await Api.Expect(normalized, HttpStatusCode.Conflict);
        var directory = Path.Combine(app.DataDirectory, "packages");
        Assert.Single(Directory.GetFiles(directory));
        app.Factory.Dispose();
        File.WriteAllText(Path.Combine(directory, "orphan.package"), "orphan");
        File.WriteAllText(Path.Combine(directory, "partial.tmp"), "partial");
        using var restarted = new TestApp(app.DataDirectory);
        using var client = restarted.CreateClient();
        using var health = await client.GetAsync("/health/ready");
        await Api.Expect(health, HttpStatusCode.OK);
        Assert.Single(Directory.GetFiles(directory));
    }
}
