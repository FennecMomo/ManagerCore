using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManagerCore.Server.Distribution;
using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ManagerCore.Tests;

public sealed class DistributionUpdateTests
{
    private const string Distribution = "/api/v1/distribution";
    private const string Agent = "/api/v1/agent/publish";
    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    private static byte[] Baseline()
    {
        var data = new byte[1024 * 1024];
        new Random(461).NextBytes(data);
        return data;
    }
    private static byte[] Changed(byte[] baseline)
    {
        var data = (byte[])baseline.Clone();
        Encoding.UTF8.GetBytes("ManagerCore incremental update").CopyTo(data, 4096);
        return data;
    }
    private static async Task<JsonElement> Publish(HttpClient client, string software, string version, byte[] bytes, string name = "app.zip", string prefix = Distribution)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(version), "version");
        form.Add(new ByteArrayContent(bytes), "package", name);
        using var response = await client.PostAsync($"{prefix}/software/{software}/releases", form);
        await Api.Expect(response, HttpStatusCode.Created);
        return await Api.Json(response);
    }
    private static async Task<JsonElement[]> History(HttpClient owner, string software, string prefix = Distribution)
    {
        using var response = await owner.GetAsync($"{prefix}/software/{software}/deltas");
        await Api.Expect(response, HttpStatusCode.OK);
        return (await Api.Json(response)).GetProperty("items").EnumerateArray().Select(x => x.Clone()).ToArray();
    }
    private static async Task<JsonElement> WaitForJob(HttpClient owner, string software, string status, string? fromVersion = null, string? toVersion = null)
    {
        JsonElement[] jobs = [];
        for (var attempt = 0; attempt < 300; attempt++)
        {
            jobs = await History(owner, software);
            var match = jobs.Where(x => (fromVersion is null || x.GetProperty("fromVersion").GetString() == fromVersion) &&
                (toVersion is null || x.GetProperty("toVersion").GetString() == toVersion)).ToArray();
            if (match.Length == 1 && match[0].GetProperty("status").GetString() == status) return match[0];
            if (match.Any(x => x.GetProperty("status").GetString() is "failed" or "skipped") && status == "ready") break;
            await Task.Delay(100);
        }
        Assert.Fail($"Expected delta {status}; got {JsonSerializer.Serialize(jobs)}");
        return default;
    }
    private static async Task<JsonElement> Updates(HttpClient client, string software, string query = "")
    {
        using var response = await client.GetAsync($"{Distribution}/software/{software}/updates" + query);
        await Api.Expect(response, HttpStatusCode.OK);
        return await Api.Json(response);
    }
    private static async Task WaitForCleanup(string dataDirectory)
    {
        var directory = Path.Combine(dataDirectory, "deltas");
        for (var attempt = 0; attempt < 100 && Directory.GetDirectories(directory).Length != 0; attempt++) await Task.Delay(20);
        Assert.Empty(Directory.GetDirectories(directory));
    }
    private static async Task<DateTime> JobUpdatedUtc(TestApp app, Guid id)
    {
        using var scope = app.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Deltas.Where(x => x.Id == id).Select(x => x.UpdatedUtc).SingleAsync();
    }
    private static async Task<HttpClient> AgentClient(TestApp app, HttpClient owner)
    {
        using var prompt = await owner.PostAsync("/api/v1/browser/agent-publish/prompt", null);
        await Api.Expect(prompt, HttpStatusCode.OK);
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await Api.Json(prompt)).GetProperty("token").GetString());
        return client;
    }

    [Fact]
    public async Task FullPublicationAutomaticallyBuildsVerifiedDeltaAndPublicDownloadSupportsRange()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_auto");
        using var anonymous = app.CreateClient();
        var software = (await Api.CreateSoftware(owner, "自动增量")).GetProperty("id").GetString()!;
        var baseline = Baseline(); var target = Changed(baseline);
        var from = await Publish(owner, software, "1.0.0", baseline);
        var to = await Publish(owner, software, "1.1.0", target);
        var job = await WaitForJob(owner, software, "ready");
        Assert.Equal(from.GetProperty("id").GetString(), job.GetProperty("fromReleaseId").GetString());
        Assert.Equal(to.GetProperty("id").GetString(), job.GetProperty("toReleaseId").GetString());
        Assert.Equal("xdelta3-3.2.1-lzma", job.GetProperty("algorithm").GetString());
        Assert.Equal(Sha(baseline), job.GetProperty("fromSha256").GetString());
        Assert.Equal(Sha(target), job.GetProperty("toSha256").GetString());
        Assert.Equal(target.Length, job.GetProperty("toSize").GetInt64());
        Assert.InRange(job.GetProperty("patchSize").GetInt64(), 1, target.Length * 6 / 10 - 1);
        var update = await Updates(anonymous, software, "?currentVersion=01.0.0.0&baseSha256=" + Sha(baseline).ToUpperInvariant());
        Assert.Equal(1, update.GetProperty("schema").GetInt32());
        Assert.Equal("1.0.0", update.GetProperty("currentVersion").GetString());
        Assert.True(update.GetProperty("updateAvailable").GetBoolean());
        Assert.Equal("1.1.0", update.GetProperty("fullPackage").GetProperty("version").GetString());
        Assert.Equal(job.GetProperty("id").GetString(), update.GetProperty("delta").GetProperty("id").GetString());
        var url = job.GetProperty("patchUrl").GetString()!;
        using var download = await anonymous.GetAsync(url);
        await Api.Expect(download, HttpStatusCode.OK);
        var patch = await download.Content.ReadAsByteArrayAsync();
        Assert.Equal(job.GetProperty("patchSize").GetInt64(), patch.LongLength);
        Assert.Equal(job.GetProperty("patchSha256").GetString(), Sha(patch));
        Assert.Equal('"' + Sha(patch) + '"', download.Headers.ETag?.Tag);
        using var range = new HttpRequestMessage(HttpMethod.Get, url);
        range.Headers.Range = new RangeHeaderValue(0, 7);
        using var partial = await anonymous.SendAsync(range);
        await Api.Expect(partial, HttpStatusCode.PartialContent);
        Assert.Equal(patch[..8], await partial.Content.ReadAsByteArrayAsync());
        using var complete = await anonymous.GetAsync(update.GetProperty("fullPackage").GetProperty("downloadUrl").GetString());
        Assert.Equal(target, await complete.Content.ReadAsByteArrayAsync());
        await WaitForCleanup(app.DataDirectory);
    }

    [Fact]
    public async Task ExactVersionAndHashAreRequiredAndSameOrNewerClientsDoNotDowngrade()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_exact");
        using var anonymous = app.CreateClient();
        var software = (await Api.CreateSoftware(owner, "精确匹配")).GetProperty("id").GetString()!;
        var baseline = Baseline();
        await Publish(owner, software, "1.0.0", baseline);
        await Publish(owner, software, "1.10.0", Changed(baseline));
        await WaitForJob(owner, software, "ready");
        foreach (var query in new[] { "?currentVersion=0.0.0", "?currentVersion=1.0.0", "?currentVersion=1.0.0&baseSha256=" + new string('0', 64), "?currentVersion=0.9.0&baseSha256=" + Sha(baseline) })
        {
            var update = await Updates(anonymous, software, query);
            Assert.True(update.GetProperty("updateAvailable").GetBoolean());
            Assert.Equal("1.10.0", update.GetProperty("fullPackage").GetProperty("version").GetString());
            Assert.Equal(JsonValueKind.Null, update.GetProperty("delta").ValueKind);
        }
        foreach (var current in new[] { "1.10.0", "2.0.0" })
        {
            var update = await Updates(anonymous, software, "?currentVersion=" + current + "&baseSha256=" + Sha(baseline));
            Assert.False(update.GetProperty("updateAvailable").GetBoolean());
            Assert.Equal("1.10.0", update.GetProperty("latest").GetProperty("version").GetString());
            Assert.Equal(JsonValueKind.Null, update.GetProperty("fullPackage").ValueKind);
            Assert.Equal(JsonValueKind.Null, update.GetProperty("delta").ValueKind);
        }
        foreach (var query in new[] { "", "?currentVersion=", "?currentVersion=nope", "?currentVersion=1.0.0&baseSha256=", "?currentVersion=1.0.0&baseSha256=invalid" })
        {
            using var invalid = await anonymous.GetAsync($"{Distribution}/software/{software}/updates" + query);
            await Api.Expect(invalid, HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task LatestLinkNeverOffersAnOlderPackageAndUnlistedUpdatesStayPrivate()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_link");
        using var other = await Api.Register(app, "updates_link_other");
        using var anonymous = app.CreateClient();
        var software = (await Api.CreateSoftware(owner, "链接更新")).GetProperty("id").GetString()!;
        await Publish(owner, software, "1.0.0", [1, 2, 3]);
        using (var link = await owner.PostAsJsonAsync($"{Distribution}/software/{software}/links", new { version = "2.0.0", url = "http://intranet:8080" })) await Api.Expect(link, HttpStatusCode.Created);
        var update = await Updates(anonymous, software, "?currentVersion=1.0.0&baseSha256=" + Sha([1, 2, 3]));
        Assert.True(update.GetProperty("updateAvailable").GetBoolean());
        Assert.Equal("link", update.GetProperty("latest").GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, update.GetProperty("fullPackage").ValueKind);
        Assert.Equal(JsonValueKind.Null, update.GetProperty("delta").ValueKind);
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            (await db.Software.SingleAsync(x => x.Id == Guid.Parse(software))).IsListed = false;
            await db.SaveChangesAsync();
        }
        foreach (var client in new[] { anonymous, other, owner })
        {
            using var hidden = await client.GetAsync($"{Distribution}/software/{software}/updates");
            await Api.Expect(hidden, HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task CookieAndAgentOwnersCanManageButOtherOwnersAndAnonymousCannot()
    {
        using var app = new TestApp();
        using var alice = await Api.Register(app, "updates_owner");
        using var bob = await Api.Register(app, "updates_other");
        using var aliceAgent = await AgentClient(app, alice);
        using var bobAgent = await AgentClient(app, bob);
        using var anonymous = app.CreateClient();
        var software = (await Api.CreateSoftware(alice, "归属隔离")).GetProperty("id").GetString()!;
        var baseline = Baseline();
        await Publish(aliceAgent, software, "1.0.0", baseline, prefix: Agent);
        await Publish(aliceAgent, software, "1.1.0", Changed(baseline), prefix: Agent);
        var job = await WaitForJob(alice, software, "ready");
        foreach (var prefix in new[] { Distribution, Agent })
        {
            var wrong = prefix == Distribution ? bob : bobAgent;
            using (var hidden = await wrong.GetAsync($"{prefix}/software/{software}/deltas")) await Api.Expect(hidden, HttpStatusCode.NotFound);
            using (var hidden = await wrong.PostAsJsonAsync($"{prefix}/software/{software}/deltas", new { fromVersion = "1.0.0", toVersion = "1.1.0", ownerId = "ignored" })) await Api.Expect(hidden, HttpStatusCode.NotFound);
            using (var denied = await anonymous.GetAsync($"{prefix}/software/{software}/deltas")) await Api.Expect(denied, HttpStatusCode.Unauthorized);
            using (var denied = await anonymous.PostAsJsonAsync($"{prefix}/software/{software}/deltas", new { fromVersion = "1.0.0", toVersion = "1.1.0" })) await Api.Expect(denied, HttpStatusCode.Unauthorized);
            var right = prefix == Distribution ? alice : aliceAgent;
            using var reused = await right.PostAsJsonAsync($"{prefix}/software/{software}/deltas", new { fromVersion = "1.0.0", toVersion = "1.1.0", ownerId = "ignored" });
            await Api.Expect(reused, HttpStatusCode.OK);
            Assert.Equal(job.GetProperty("id").GetString(), (await Api.Json(reused)).GetProperty("id").GetString());
        }
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            (await db.Software.SingleAsync(x => x.Id == Guid.Parse(software))).IsListed = false;
            await db.SaveChangesAsync();
        }
        var url = job.GetProperty("patchUrl").GetString();
        using (var hidden = await anonymous.GetAsync(url)) await Api.Expect(hidden, HttpStatusCode.NotFound);
        using (var hidden = await bob.GetAsync(url)) await Api.Expect(hidden, HttpStatusCode.NotFound);
        using (var allowed = await alice.GetAsync(url)) await Api.Expect(allowed, HttpStatusCode.OK);
    }

    [Fact]
    public async Task CorruptBaselineFailsOnlyTheDeltaAndExplicitRetryCanRecover()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_corrupt");
        using var anonymous = app.CreateClient();
        var software = (await Api.CreateSoftware(owner, "基包损坏")).GetProperty("id").GetString()!;
        var baseline = Baseline(); var target = Changed(baseline);
        var from = await Publish(owner, software, "1.0.0", baseline);
        var packages = app.Factory.Services.GetRequiredService<PackageStorage>();
        var basePath = packages.PathFor(from.GetProperty("id").GetGuid());
        await File.WriteAllBytesAsync(basePath, new byte[baseline.Length]);
        await Publish(owner, software, "1.1.0", target);
        var failed = await WaitForJob(owner, software, "failed");
        Assert.Contains("基版本", failed.GetProperty("reason").GetString());
        var update = await Updates(anonymous, software, "?currentVersion=1.0.0&baseSha256=" + Sha(baseline));
        Assert.Equal(JsonValueKind.Null, update.GetProperty("delta").ValueKind);
        using (var full = await anonymous.GetAsync(update.GetProperty("fullPackage").GetProperty("downloadUrl").GetString())) Assert.Equal(target, await full.Content.ReadAsByteArrayAsync());
        var failedUpdatedUtc = await JobUpdatedUtc(app, failed.GetProperty("id").GetGuid());
        app.Factory.Dispose();
        using var restarted = new TestApp(app.DataDirectory);
        using var restartedOwner = restarted.CreateClient();
        using (var login = await restartedOwner.PostAsJsonAsync("/api/v1/account/login", new { username = "updates_corrupt", password = Api.Password })) await Api.Expect(login, HttpStatusCode.OK);
        Assert.Equal("failed", Assert.Single(await History(restartedOwner, software)).GetProperty("status").GetString());
        Assert.Equal(failedUpdatedUtc, await JobUpdatedUtc(restarted, failed.GetProperty("id").GetGuid()));
        await File.WriteAllBytesAsync(basePath, baseline);
        using (var retry = await restartedOwner.PostAsJsonAsync($"{Distribution}/software/{software}/deltas", new { fromVersion = "1.0.0", toVersion = "1.1.0" })) await Api.Expect(retry, HttpStatusCode.Accepted);
        var ready = await WaitForJob(restartedOwner, software, "ready");
        Assert.Equal(failed.GetProperty("id").GetString(), ready.GetProperty("id").GetString());
        await WaitForCleanup(app.DataDirectory);
    }

    [Fact]
    public async Task InefficientDeltaIsSkippedWhileCompletePackageRemainsAvailable()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_skip");
        using var anonymous = app.CreateClient();
        var software = (await Api.CreateSoftware(owner, "完整回退")).GetProperty("id").GetString()!;
        var target = new byte[1024 * 1024]; new Random(987).NextBytes(target);
        await Publish(owner, software, "1.0.0", Baseline());
        await Publish(owner, software, "1.1.0", target);
        var skipped = await WaitForJob(owner, software, "skipped");
        Assert.Contains("60%", skipped.GetProperty("reason").GetString());
        Assert.Empty(Directory.GetFiles(Path.Combine(app.DataDirectory, "deltas")));
        await WaitForCleanup(app.DataDirectory);
        var update = await Updates(anonymous, software, "?currentVersion=1.0.0&baseSha256=" + Sha(Baseline()));
        Assert.Equal(JsonValueKind.Null, update.GetProperty("delta").ValueKind);
        using var full = await anonymous.GetAsync(update.GetProperty("fullPackage").GetProperty("downloadUrl").GetString());
        Assert.Equal(target, await full.Content.ReadAsByteArrayAsync());
        var skippedUpdatedUtc = await JobUpdatedUtc(app, skipped.GetProperty("id").GetGuid());
        app.Factory.Dispose();
        using var restarted = new TestApp(app.DataDirectory);
        using var restartedOwner = restarted.CreateClient();
        using (var login = await restartedOwner.PostAsJsonAsync("/api/v1/account/login", new { username = "updates_skip", password = Api.Password })) await Api.Expect(login, HttpStatusCode.OK);
        Assert.Equal("skipped", Assert.Single(await History(restartedOwner, software)).GetProperty("status").GetString());
        Assert.Equal(skippedUpdatedUtc, await JobUpdatedUtc(restarted, skipped.GetProperty("id").GetGuid()));
        using var retry = await restartedOwner.PostAsJsonAsync($"{Distribution}/software/{software}/deltas", new { fromVersion = "1.0.0", toVersion = "1.1.0" });
        await Api.Expect(retry, HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task MissingPatchFallsBackAndConcurrentExplicitRetriesReuseOneDurableJob()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_missing");
        using var anonymous = app.CreateClient();
        var software = (await Api.CreateSoftware(owner, "丢失补丁")).GetProperty("id").GetString()!;
        var baseline = Baseline();
        await Publish(owner, software, "1.0.0", baseline);
        await Publish(owner, software, "1.1.0", Changed(baseline));
        var ready = await WaitForJob(owner, software, "ready");
        var storage = app.Factory.Services.GetRequiredService<DeltaStorage>();
        File.Delete(storage.PathFor(ready.GetProperty("id").GetGuid()));
        var update = await Updates(anonymous, software, "?currentVersion=1.0.0&baseSha256=" + Sha(baseline));
        Assert.Equal(JsonValueKind.Null, update.GetProperty("delta").ValueKind);
        Assert.Equal("package", update.GetProperty("fullPackage").GetProperty("kind").GetString());
        using (var missing = await anonymous.GetAsync(ready.GetProperty("patchUrl").GetString())) await Api.Expect(missing, HttpStatusCode.NotFound);
        Assert.Equal("failed", Assert.Single(await History(owner, software)).GetProperty("status").GetString());
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => owner.PostAsJsonAsync($"{Distribution}/software/{software}/deltas", new { fromVersion = "1.0.0", toVersion = "1.1.0" })));
        try
        {
            foreach (var response in responses)
            {
                await Api.Expect(response, HttpStatusCode.Accepted, HttpStatusCode.OK);
                Assert.Equal(ready.GetProperty("id").GetString(), (await Api.Json(response)).GetProperty("id").GetString());
            }
        }
        finally { foreach (var response in responses) response.Dispose(); }
        var rebuilt = await WaitForJob(owner, software, "ready");
        Assert.Equal(ready.GetProperty("id").GetString(), rebuilt.GetProperty("id").GetString());
        Assert.Single(await History(owner, software));
    }

    [Fact]
    public async Task SameLengthCorruptPatchCanBeExplicitlyRebuiltWithItsHashRestored()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_patch_hash");
        using var agent = await AgentClient(app, owner);
        using var anonymous = app.CreateClient();
        var software = (await Api.CreateSoftware(owner, "同长度损坏补丁")).GetProperty("id").GetString()!;
        var baseline = Baseline();
        await Publish(owner, software, "1.0.0", baseline);
        await Publish(owner, software, "1.1.0", Changed(baseline));
        var original = await WaitForJob(owner, software, "ready");
        await WaitForCleanup(app.DataDirectory);
        var path = app.Factory.Services.GetRequiredService<DeltaStorage>().PathFor(original.GetProperty("id").GetGuid());
        var corrupted = await File.ReadAllBytesAsync(path);
        corrupted[corrupted.Length / 2] ^= 0x7f;
        await File.WriteAllBytesAsync(path, corrupted);
        Assert.Equal(original.GetProperty("patchSize").GetInt64(), new FileInfo(path).Length);
        Assert.NotEqual(original.GetProperty("patchSha256").GetString(), Sha(corrupted));
        using (var retry = await agent.PostAsJsonAsync($"{Agent}/software/{software}/deltas", new { fromVersion = "1.0.0", toVersion = "1.1.0" }))
        {
            await Api.Expect(retry, HttpStatusCode.Accepted);
            Assert.Equal(original.GetProperty("id").GetString(), (await Api.Json(retry)).GetProperty("id").GetString());
        }
        var rebuilt = await WaitForJob(owner, software, "ready");
        using var download = await anonymous.GetAsync(rebuilt.GetProperty("patchUrl").GetString());
        await Api.Expect(download, HttpStatusCode.OK);
        Assert.Equal(original.GetProperty("patchSha256").GetString(), rebuilt.GetProperty("patchSha256").GetString());
        Assert.Equal(rebuilt.GetProperty("patchSha256").GetString(), Sha(await download.Content.ReadAsByteArrayAsync()));
        using var reused = await owner.PostAsJsonAsync($"{Distribution}/software/{software}/deltas", new { fromVersion = "1.0.0", toVersion = "1.1.0" });
        await Api.Expect(reused, HttpStatusCode.OK);
        Assert.Single(await History(owner, software));
    }

    [Fact]
    public async Task StartupBackfillsACommittedReleaseWithoutAJobAndPreservesOtherPairs()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_backfill");
        var software = (await Api.CreateSoftware(owner, "补齐自动任务")).GetProperty("id").GetString()!;
        var baseline = Baseline();
        var middle = Changed(baseline);
        var target = (byte[])middle.Clone(); target[8192] ^= 0x51;
        await Publish(owner, software, "1.0.0", baseline);
        await Publish(owner, software, "1.1.0", middle);
        var earlierPair = await WaitForJob(owner, software, "ready", "1.0.0", "1.1.0");
        await Publish(owner, software, "1.2.0", target);
        var missingPair = await WaitForJob(owner, software, "ready", "1.1.0", "1.2.0");
        using (var explicitRequest = await owner.PostAsJsonAsync($"{Distribution}/software/{software}/deltas", new { fromVersion = "1.0.0", toVersion = "1.2.0" })) await Api.Expect(explicitRequest, HttpStatusCode.Accepted);
        var explicitPair = await WaitForJob(owner, software, "ready", "1.0.0", "1.2.0");
        app.Factory.Dispose();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseSqlite("Data Source=" + Path.Combine(app.DataDirectory, "managercore.db")).Options;
        await using (var db = new PlatformDbContext(options))
        {
            // Keep the real complete releases, but simulate a crash before the latest automatic queue insert.
            db.Deltas.Remove(await db.Deltas.SingleAsync(x => x.Id == missingPair.GetProperty("id").GetGuid()));
            await db.SaveChangesAsync();
            Assert.Equal(3, await db.Releases.CountAsync());
        }
        using var restarted = new TestApp(app.DataDirectory);
        using var restartedOwner = restarted.CreateClient();
        using (var login = await restartedOwner.PostAsJsonAsync("/api/v1/account/login", new { username = "updates_backfill", password = Api.Password })) await Api.Expect(login, HttpStatusCode.OK);
        var recovered = await WaitForJob(restartedOwner, software, "ready", "1.1.0", "1.2.0");
        Assert.NotEqual(missingPair.GetProperty("id").GetString(), recovered.GetProperty("id").GetString());
        var history = await History(restartedOwner, software);
        Assert.Equal(3, history.Length);
        Assert.Contains(history, x => x.GetProperty("id").GetString() == earlierPair.GetProperty("id").GetString());
        Assert.Contains(history, x => x.GetProperty("id").GetString() == explicitPair.GetProperty("id").GetString());
        var update = await Updates(restartedOwner, software, "?currentVersion=1.1.0&baseSha256=" + Sha(middle));
        Assert.Equal(recovered.GetProperty("id").GetString(), update.GetProperty("delta").GetProperty("id").GetString());
        Assert.Equal(3, Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")).Length);
    }

    [Theory]
    [InlineData(DeltaStatus.Pending)]
    [InlineData(DeltaStatus.Building)]
    public async Task RestartResumesInterruptedJobCleansOrphansAndKeepsCompleteReleases(string interruptedStatus)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_restart");
        var software = (await Api.CreateSoftware(owner, "重启恢复")).GetProperty("id").GetString()!;
        var baseline = Baseline();
        await Publish(owner, software, "1.0.0", baseline);
        await Publish(owner, software, "1.1.0", Changed(baseline));
        var ready = await WaitForJob(owner, software, "ready");
        app.Factory.Dispose();
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseSqlite("Data Source=" + Path.Combine(app.DataDirectory, "managercore.db")).Options;
        await using (var db = new PlatformDbContext(options))
        {
            var job = await db.Deltas.SingleAsync();
            job.Status = interruptedStatus;
            await db.SaveChangesAsync();
        }
        var directory = Path.Combine(app.DataDirectory, "deltas");
        var orphan = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".delta");
        File.WriteAllText(orphan, "orphan");
        File.WriteAllText(Path.Combine(directory, "interrupted.tmp"), "partial");
        var work = Path.Combine(directory, "work-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work); File.WriteAllText(Path.Combine(work, "partial"), "partial");
        using var restarted = new TestApp(app.DataDirectory);
        using var client = restarted.CreateClient();
        using (var login = await client.PostAsJsonAsync("/api/v1/account/login", new { username = "updates_restart", password = Api.Password })) await Api.Expect(login, HttpStatusCode.OK);
        var recovered = await WaitForJob(client, software, "ready");
        Assert.Equal(ready.GetProperty("id").GetString(), recovered.GetProperty("id").GetString());
        Assert.False(File.Exists(orphan));
        Assert.False(File.Exists(Path.Combine(directory, "interrupted.tmp")));
        Assert.False(Directory.Exists(work));
        Assert.Single(Directory.GetFiles(directory));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")).Length);
        var update = await Updates(client, software, "?currentVersion=1.0.0&baseSha256=" + Sha(baseline));
        Assert.Equal(recovered.GetProperty("id").GetString(), update.GetProperty("delta").GetProperty("id").GetString());
    }

    [Fact]
    public async Task AutomaticBaseSelectionUsesSameExtensionAndLateOldPackageCanSupplyTheBase()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_late");
        var software = (await Api.CreateSoftware(owner, "晚到基包")).GetProperty("id").GetString()!;
        var baseline = Baseline();
        await Publish(owner, software, "1.0.0", baseline, name: "app.exe");
        await Publish(owner, software, "2.0.0", Changed(baseline), name: "app.zip");
        Assert.Empty(await History(owner, software));
        await Publish(owner, software, "1.5.0", baseline, name: "old.zip");
        var job = await WaitForJob(owner, software, "ready");
        Assert.Equal("1.5.0", job.GetProperty("fromVersion").GetString());
        Assert.Equal("2.0.0", job.GetProperty("toVersion").GetString());
    }

    [Fact]
    public async Task InvalidAndLinkPairsDoNotCreateJobs()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "updates_invalid");
        var software = (await Api.CreateSoftware(owner, "无效增量输入")).GetProperty("id").GetString()!;
        await Publish(owner, software, "1.0.0", [1]);
        using (var link = await owner.PostAsJsonAsync($"{Distribution}/software/{software}/links", new { version = "2.0.0", url = "http://intranet" })) await Api.Expect(link, HttpStatusCode.Created);
        foreach (var pair in new[] { ("oops", "2.0.0"), ("2.0.0", "1.0.0"), ("1.0.0", "1.0.0"), ("1.0.0", "2.0.0") })
        {
            using var invalid = await owner.PostAsJsonAsync($"{Distribution}/software/{software}/deltas", new { fromVersion = pair.Item1, toVersion = pair.Item2 });
            await Api.Expect(invalid, HttpStatusCode.BadRequest);
        }
        using (var missing = await owner.PostAsJsonAsync($"{Distribution}/software/{software}/deltas", new { fromVersion = "0.9.0", toVersion = "1.0.0" })) await Api.Expect(missing, HttpStatusCode.NotFound);
        using (var malformed = await owner.PostAsync($"{Distribution}/software/{software}/deltas", new StringContent("{ invalid", Encoding.UTF8, "application/json"))) await Api.Expect(malformed, HttpStatusCode.BadRequest);
        using (var unsupported = await owner.PostAsync($"{Distribution}/software/{software}/deltas", new StringContent("{}"))) await Api.Expect(unsupported, HttpStatusCode.UnsupportedMediaType);
        Assert.Empty(await History(owner, software));
    }
}
