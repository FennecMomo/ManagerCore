using System.Net;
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

public sealed class LinkPublishingTests
{
    private const string Prefix = "/api/v1/distribution";

    [Theory]
    [InlineData("HTTP://Example.COM:80", "http://example.com/")]
    [InlineData("https://app.example.invalid/entry?x=1#home", "https://app.example.invalid/entry?x=1#home")]
    [InlineData("http://root.internal:5088/application", "http://root.internal:5088/application")]
    [InlineData("http://192.168.1.5:8080/app", "http://192.168.1.5:8080/app")]
    [InlineData("http://127.0.0.1:9", "http://127.0.0.1:9/")]
    [InlineData("https://[::1]:443/application", "https://[::1]/application")]
    public async Task AbsoluteHttpAddressesArePublishedWithoutFetchingAndBecomePublic(string url, string normalized)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "link_address");
        var softwareId = (await Api.CreateSoftware(owner, "网址应用")).GetProperty("id").GetString()!;
        await HideSoftware(app, softwareId);
        using var anonymous = app.CreateClient();
        using (var hidden = await anonymous.GetAsync(Prefix + "/market")) Assert.Empty((await Api.Json(hidden)).GetProperty("items").EnumerateArray());
        using var published = await PostLink(owner, softwareId, "01.2.0.0", url);
        await Api.Expect(published, HttpStatusCode.Created);
        var release = await Api.Json(published);
        Assert.Equal("1.2.0", release.GetProperty("version").GetString());
        AssertLink(release, normalized);
        Assert.EndsWith("Z", release.GetProperty("publishedUtc").GetString());
        using (var market = await anonymous.GetAsync(Prefix + "/market"))
        {
            await Api.Expect(market, HttpStatusCode.OK);
            var item = Assert.Single((await Api.Json(market)).GetProperty("items").EnumerateArray());
            Assert.Equal(softwareId, item.GetProperty("id").GetString());
            AssertLink(item.GetProperty("release"), normalized);
        }
        using var redirect = await anonymous.GetAsync($"{Prefix}/releases/{release.GetProperty("id").GetString()}/download");
        await Api.Expect(redirect, HttpStatusCode.Found);
        Assert.Equal(normalized, redirect.Headers.Location?.AbsoluteUri);
        Assert.Empty(Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/relative/app")]
    [InlineData("//example.com/app")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/app.exe")]
    [InlineData("ftp://example.com/app.zip")]
    [InlineData("http://")]
    [InlineData("https://example.com/app\r\nX-Test: bad")]
    public async Task InvalidOrNonHttpAddressesDoNotCreateReleases(string? url)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "link_invalid_url");
        var id = (await Api.CreateSoftware(owner, "地址校验")).GetProperty("id").GetString()!;
        using var invalid = await PostLink(owner, id, "1.0.0", url);
        await Api.Expect(invalid, HttpStatusCode.BadRequest);
        using var history = await owner.GetAsync($"{Prefix}/software/{id}/releases");
        Assert.Empty((await Api.Json(history)).GetProperty("items").EnumerateArray());
        Assert.Empty(Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("v1.0.0")]
    [InlineData("-1.0.0")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1000000000.0.0")]
    public async Task LinkVersionsUseTheSameNumericRulesAsPackages(string version)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "link_invalid_version");
        var id = (await Api.CreateSoftware(owner, "版本校验")).GetProperty("id").GetString()!;
        using var invalid = await PostLink(owner, id, version, "http://root.internal/app");
        await Api.Expect(invalid, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task LinkPublishingRequiresItsOwnerAndHiddenRedirectsRemainPrivate()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "link_owner");
        using var other = await Api.Register(app, "link_other");
        using var anonymous = app.CreateClient();
        var id = (await Api.CreateSoftware(owner, "归属地址")).GetProperty("id").GetString()!;
        using (var denied = await PostLink(anonymous, id, "1.0.0", "http://root.internal/app")) await Api.Expect(denied, HttpStatusCode.Unauthorized);
        using (var denied = await PostLink(other, id, "1.0.0", "http://root.internal/app")) await Api.Expect(denied, HttpStatusCode.NotFound);
        using var published = await PostLink(owner, id, "1.0.0", "http://root.internal/app");
        await Api.Expect(published, HttpStatusCode.Created);
        var releaseId = (await Api.Json(published)).GetProperty("id").GetString();
        await HideSoftware(app, id);
        foreach (var client in new[] { anonymous, other })
        {
            using var denied = await client.GetAsync($"{Prefix}/releases/{releaseId}/download");
            await Api.Expect(denied, HttpStatusCode.NotFound);
        }
        using var own = await owner.GetAsync($"{Prefix}/releases/{releaseId}/download");
        await Api.Expect(own, HttpStatusCode.Found);
        Assert.Equal("http://root.internal/app", own.Headers.Location?.AbsoluteUri);
    }

    [Fact]
    public async Task PackageAndLinkVersionsShareOneImmutableVersionNamespace()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "link_versions");
        var one = (await Api.CreateSoftware(owner, "混合发行一")).GetProperty("id").GetString()!;
        var two = (await Api.CreateSoftware(owner, "混合发行二")).GetProperty("id").GetString()!;
        using (var latest = await PostLink(owner, one, "1.10.0", "https://example.invalid/new")) await Api.Expect(latest, HttpStatusCode.Created);
        using (var older = await PostLink(owner, one, "1.9.0", "https://example.invalid/old")) await Api.Expect(older, HttpStatusCode.Created);
        using (var duplicate = await PostLink(owner, one, "01.010.000.0", "https://example.invalid/different")) await Api.Expect(duplicate, HttpStatusCode.Conflict);
        using (var packageConflict = await PostPackage(owner, one, "1.10.0")) await Api.Expect(packageConflict, HttpStatusCode.Conflict);
        using (var package = await PostPackage(owner, one, "2.0.0")) await Api.Expect(package, HttpStatusCode.Created);
        using (var linkConflict = await PostLink(owner, one, "02.0.0.0", "https://example.invalid/app")) await Api.Expect(linkConflict, HttpStatusCode.Conflict);
        using (var otherSoftware = await PostLink(owner, two, "1.10.0", "https://example.invalid/other")) await Api.Expect(otherSoftware, HttpStatusCode.Created);
        using var history = await owner.GetAsync($"{Prefix}/software/{one}/releases");
        var releases = (await Api.Json(history)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { "2.0.0", "1.10.0", "1.9.0" }, releases.Select(item => item.GetProperty("version").GetString()));
        Assert.Equal("package", releases[0].GetProperty("kind").GetString());
        Assert.Equal($"{Prefix}/releases/{releases[0].GetProperty("id").GetString()}/download", releases[0].GetProperty("downloadUrl").GetString());
        AssertLink(releases[1], "https://example.invalid/new");
        Assert.Single(Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")));
    }

    [Fact]
    public async Task ConcurrentLinkAndMixedPackagePublishingOnlyCommitsOneVersion()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "link_concurrent");
        var id = (await Api.CreateSoftware(owner, "并发地址")).GetProperty("id").GetString()!;
        var replies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PostLink(owner, id, "1.0.0", "http://root.internal/app")));
        try
        {
            Assert.Single(replies, response => response.StatusCode == HttpStatusCode.Created);
            Assert.Equal(3, replies.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        }
        finally { foreach (var reply in replies) reply.Dispose(); }
        var mixed = await Task.WhenAll(PostLink(owner, id, "2.0.0", "http://root.internal/app2"), PostPackage(owner, id, "2.0.0"));
        try
        {
            Assert.Single(mixed, response => response.StatusCode == HttpStatusCode.Created);
            Assert.Single(mixed, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var reply in mixed) reply.Dispose(); }
        using var history = await owner.GetAsync($"{Prefix}/software/{id}/releases");
        var releases = (await Api.Json(history)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, releases.Length);
        Assert.Equal(releases.Count(item => item.GetProperty("kind").GetString() == "package"), Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")).Length);
    }

    [Fact]
    public async Task OldPackageSchemaUpgradesWithoutLosingDownloadsAndLinksPersistAcrossRestart()
    {
        using var first = new TestApp();
        using var owner = await Api.Register(first, "link_upgrade");
        var id = (await Api.CreateSoftware(owner, "升级前安装包")).GetProperty("id").GetString()!;
        using var uploaded = await PostPackage(owner, id, "1.0.0");
        await Api.Expect(uploaded, HttpStatusCode.Created);
        var releaseId = (await Api.Json(uploaded)).GetProperty("id").GetString();
        first.Factory.Dispose();
        await using (var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseSqlite("Data Source=" + Path.Combine(first.DataDirectory, "managercore.db")).Options))
            await db.GetService<IMigrator>().MigrateAsync("20261022012733_FeedbackAutoRegistration");
        using var upgraded = new TestApp(first.DataDirectory);
        using var client = upgraded.CreateClient();
        using (var login = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/login", new { username = "link_upgrade", password = Api.Password })) await Api.Expect(login, HttpStatusCode.OK);
        using (var history = await client.GetAsync($"{Prefix}/software/{id}/releases"))
        {
            var old = Assert.Single((await Api.Json(history)).GetProperty("items").EnumerateArray());
            Assert.Equal(releaseId, old.GetProperty("id").GetString());
            Assert.Equal("package", old.GetProperty("kind").GetString());
        }
        using (var download = await client.GetAsync($"{Prefix}/releases/{releaseId}/download"))
        {
            await Api.Expect(download, HttpStatusCode.OK);
            Assert.Equal(PackageBytes, await download.Content.ReadAsByteArrayAsync());
        }
        using var linked = await PostLink(client, id, "2.0.0", "http://root.internal:5088/app");
        await Api.Expect(linked, HttpStatusCode.Created);
        var linkId = (await Api.Json(linked)).GetProperty("id").GetString();
        upgraded.Factory.Dispose();
        using var restarted = new TestApp(first.DataDirectory);
        using var anonymous = restarted.CreateClient();
        using (var market = await anonymous.GetAsync(Prefix + "/market"))
        {
            var release = Assert.Single((await Api.Json(market)).GetProperty("items").EnumerateArray()).GetProperty("release");
            Assert.Equal(linkId, release.GetProperty("id").GetString());
            AssertLink(release, "http://root.internal:5088/app");
        }
        using (var oldDownload = await anonymous.GetAsync($"{Prefix}/releases/{releaseId}/download"))
        {
            await Api.Expect(oldDownload, HttpStatusCode.OK);
            var actual = await oldDownload.Content.ReadAsByteArrayAsync();
            Assert.Equal(SHA256.HashData(PackageBytes), SHA256.HashData(actual));
        }
        Assert.Single(Directory.GetFiles(Path.Combine(first.DataDirectory, "packages")));
    }

    private static readonly byte[] PackageBytes = Encoding.UTF8.GetBytes("既有安装包字节");

    private static Task<HttpResponseMessage> PostLink(HttpClient owner, string id, string version, string? url) =>
        owner.PostAsJsonAsync($"{Prefix}/software/{id}/links", new { version, url });

    private static async Task<HttpResponseMessage> PostPackage(HttpClient owner, string id, string version)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(version), "version");
        form.Add(new ByteArrayContent(PackageBytes), "package", "old.zip");
        using var csrf = await owner.GetAsync("/api/v1/account/csrf");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/software/{id}/releases") { Content = form };
        request.Headers.Add("X-CSRF-Token", (await Api.Json(csrf)).GetProperty("token").GetString());
        return await owner.SendAsync(request);
    }

    private static void AssertLink(JsonElement release, string url)
    {
        Assert.Equal("link", release.GetProperty("kind").GetString());
        Assert.Equal(url, release.GetProperty("url").GetString());
        Assert.Equal(url, release.GetProperty("downloadUrl").GetString());
        Assert.Equal(0, release.GetProperty("size").GetInt64());
        Assert.Equal("", release.GetProperty("sha256").GetString());
    }

    private static async Task HideSoftware(TestApp app, string id)
    {
        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var softwareId = Guid.Parse(id);
        (await db.Software.SingleAsync(item => item.Id == softwareId)).IsListed = false;
        await db.SaveChangesAsync();
    }
}
