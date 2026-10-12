using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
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
        using (var forbidden = await Publish(alice, a, "1.0.0", csrf: false)) await Api.Expect(forbidden, HttpStatusCode.BadRequest);
        using (var forbidden = await anonymous.GetAsync($"{Prefix}/market")) await Api.Expect(forbidden, HttpStatusCode.Unauthorized);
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
            using (var forbidden = await anonymous.GetAsync(url)) await Api.Expect(forbidden, HttpStatusCode.Unauthorized);
            using var download = await bob.GetAsync(url);
            await Api.Expect(download, HttpStatusCode.OK);
            var bytes = await download.Content.ReadAsByteArrayAsync();
            Assert.Equal("test package", Encoding.UTF8.GetString(bytes));
            Assert.Equal(release.GetProperty("sha256").GetString(), Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
            using var range = new HttpRequestMessage(HttpMethod.Get, url);
            range.Headers.Range = new RangeHeaderValue(0, 3);
            using var partial = await bob.SendAsync(range);
            await Api.Expect(partial, HttpStatusCode.PartialContent);
            Assert.Equal("test", await partial.Content.ReadAsStringAsync());
        }
        app.Factory.Dispose();
        using var restarted = new TestApp(app.DataDirectory);
        using var client = restarted.CreateClient();
        using (var login = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/login", new { username = "market_alice", password = Api.Password })) await Api.Expect(login, HttpStatusCode.OK);
        using var history = await client.GetAsync($"{Prefix}/software/{a}/releases");
        Assert.Equal(2, (await Api.Json(history)).GetProperty("items").GetArrayLength());
        Assert.Equal(2, Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")).Length);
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
