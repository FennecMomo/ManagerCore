using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace ManagerCore.Tests;

public sealed class AgentPublishingTests
{
    private const string ApiBase = "/api/v1/agent/publish";
    private const string PromptPath = "/api/v1/browser/agent-publish/prompt";
    private const string SkillPath = "/api/v1/browser/skills/managercore-publish/SKILL.md";
    private const string DownloadPath = "/api/v1/browser/skills/managercore-publish/download";

    [Fact]
    public async Task SoftwareJsonAuthenticationPrecedesBodyValidationAndAuthorizedJsonIsBounded()
    {
        using var app = new TestApp();
        using var anonymous = app.CreateClient();
        const string malformed = "{ invalid json";
        var oversized = new string(' ', 32 * 1024) + "{}";
        foreach (var body in new[] { malformed, oversized })
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var rejected = await anonymous.PostAsync(ApiBase + "/software", content);
            await Api.Expect(rejected, HttpStatusCode.Unauthorized);
        }
        using var owner = await Api.Register(app, "agent_json_boundary");
        using var agent = BearerClient(app, (await Prompt(owner)).GetProperty("token").GetString()!);
        using (var content = new StringContent(malformed, Encoding.UTF8, "application/json"))
        using (var invalid = await agent.PostAsync(ApiBase + "/software", content)) await Api.Expect(invalid, HttpStatusCode.BadRequest);
        using (var content = new StringContent("{}", Encoding.UTF8, "text/plain"))
        using (var unsupported = await agent.PostAsync(ApiBase + "/software", content)) await Api.Expect(unsupported, HttpStatusCode.UnsupportedMediaType);
        using (var content = new StringContent(oversized, Encoding.UTF8, "application/json"))
        using (var tooLarge = await agent.PostAsync(ApiBase + "/software", content)) await Api.Expect(tooLarge, HttpStatusCode.RequestEntityTooLarge);
        using (var content = new UnknownLengthJsonContent(oversized))
        using (var tooLarge = await agent.PostAsync(ApiBase + "/software", content)) await Api.Expect(tooLarge, HttpStatusCode.RequestEntityTooLarge);
        using (var emptyList = await agent.GetAsync(ApiBase + "/software")) Assert.Empty((await Api.Json(emptyList)).GetProperty("items").EnumerateArray());
        var created = await Create(agent, "com.test.json.boundary", "合法 JSON 软件");
        Assert.Equal("com.test.json.boundary", created.GetProperty("softwareKey").GetString());
        using var list = await agent.GetAsync(ApiBase + "/software");
        Assert.Equal(created.GetProperty("id").GetString(), Assert.Single((await Api.Json(list)).GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
    }

    [Fact]
    public async Task PromptRequiresLoginAndCsrfWhilePublicSkillBundleContainsOnlyReusableAssets()
    {
        using var app = new TestApp();
        using var anonymous = app.CreateClient();
        using (var forbidden = await Api.Mutate(anonymous, HttpMethod.Post, PromptPath)) await Api.Expect(forbidden, HttpStatusCode.Unauthorized);
        using var owner = await Api.Register(app, "agent_assets");
        using (var noCsrf = await owner.PostAsync(PromptPath, null)) await Api.Expect(noCsrf, HttpStatusCode.BadRequest);
        var before = DateTimeOffset.UtcNow;
        var prompt = await Prompt(owner);
        var token = prompt.GetProperty("token").GetString()!;
        var expires = prompt.GetProperty("expiresUtc").GetDateTimeOffset();
        Assert.InRange(expires, before.AddMinutes(29), DateTimeOffset.UtcNow.AddMinutes(31));
        Assert.Equal(ApiBase, prompt.GetProperty("apiBase").GetString());
        Assert.Equal(SkillPath, prompt.GetProperty("skillPath").GetString());
        using var skill = await anonymous.GetAsync(SkillPath);
        await Api.Expect(skill, HttpStatusCode.OK);
        Assert.Equal("text/markdown", skill.Content.Headers.ContentType?.MediaType);
        var markdown = await skill.Content.ReadAsStringAsync();
        Assert.Contains("managercore-publish", markdown);
        Assert.DoesNotContain(token, markdown);
        using var bundle = await anonymous.GetAsync(DownloadPath);
        await Api.Expect(bundle, HttpStatusCode.OK);
        Assert.Equal("application/zip", bundle.Content.Headers.ContentType?.MediaType);
        var bytes = await bundle.Content.ReadAsByteArrayAsync();
        using var zip = new ZipArchive(new MemoryStream(bytes));
        Assert.Equal(new[] { "managercore-publish/SKILL.md", "managercore-publish/references/api.md", "managercore-publish/scripts/publish.py" },
            zip.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal).ToArray());
        foreach (var entry in zip.Entries)
        {
            using var text = new StreamReader(entry.Open());
            var content = await text.ReadToEndAsync();
            Assert.DoesNotContain(token, content);
            if (entry.FullName.EndsWith("/SKILL.md", StringComparison.Ordinal)) Assert.Equal(markdown, content);
        }
        using var catalog = await anonymous.GetAsync("/api/v1/browser/skills");
        await Api.Expect(catalog, HttpStatusCode.OK);
        var item = Assert.Single((await Api.Json(catalog)).GetProperty("items").EnumerateArray());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), item.GetProperty("sha256").GetString());
    }

    [Fact]
    public async Task PublishingRequiresBearerAndNeitherFeedbackGrantsNorCookiesSubstituteForIt()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "agent_bearer");
        using (var cookieOnly = await owner.GetAsync(ApiBase + "/software")) await Api.Expect(cookieOnly, HttpStatusCode.Unauthorized);
        using var anonymous = app.CreateClient();
        using (var noToken = await anonymous.GetAsync(ApiBase + "/software")) await Api.Expect(noToken, HttpStatusCode.Unauthorized);
        var prompt = await Prompt(owner);
        var token = prompt.GetProperty("token").GetString()!;
        using (var queryToken = await anonymous.GetAsync(ApiBase + "/software?token=" + Uri.EscapeDataString(token))) await Api.Expect(queryToken, HttpStatusCode.Unauthorized);
        foreach (var authorization in new[] { "Basic " + token, "Bearer " + token + "tampered", "Bearer " + new string('a', 4097), "Bearer bad token" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ApiBase + "/software");
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            using var rejected = await anonymous.SendAsync(request);
            await Api.Expect(rejected, HttpStatusCode.Unauthorized);
        }
        using var registration = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/software/feedback-registration", new { softwareKey = "com.test.agent.grant", name = "反馈凭据" });
        var registrationToken = (await Api.Json(registration)).GetProperty("registrationToken").GetString()!;
        using (var wrongPurpose = BearerClient(app, registrationToken))
        using (var rejected = await wrongPurpose.GetAsync(ApiBase + "/software")) await Api.Expect(rejected, HttpStatusCode.Unauthorized);
        using var agent = BearerClient(app, token);
        var software = await Create(agent, "com.test.agent.private");
        var id = software.GetProperty("id").GetString()!;
        foreach (var path in new[] { "/api/v1/account/me", "/api/v1/software", "/api/v1/manage/feedback", "/api/v1/manage/feedback/stats", $"/api/v1/distribution/software/{id}/releases" })
        {
            using var privateApi = await agent.GetAsync(path);
            await Api.Expect(privateApi, HttpStatusCode.Unauthorized);
        }
        using var feedbackClient = app.CreateClient();
        feedbackClient.DefaultRequestHeaders.Add("X-Software-Registration", token);
        using var wrongFeedbackPurpose = await Api.Submit(feedbackClient, Api.Draft(id), Api.Token());
        await Api.Expect(wrongFeedbackPurpose, HttpStatusCode.NotFound);
        using var duplicateHeader = new HttpRequestMessage(HttpMethod.Get, ApiBase + "/software");
        duplicateHeader.Headers.TryAddWithoutValidation("Authorization", new[] { "Bearer " + token, "Bearer " + token });
        using var duplicate = await anonymous.SendAsync(duplicateHeader);
        await Api.Expect(duplicate, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task BearerOwnerWinsOverAnotherBrowserCookieAndCannotPublishOtherOwnersSoftware()
    {
        using var app = new TestApp();
        using var alice = await Api.Register(app, "agent_alice");
        using var bob = await Api.Register(app, "agent_bob");
        var aliceToken = (await Prompt(alice)).GetProperty("token").GetString()!;
        using var aliceAgent = BearerClient(app, aliceToken);
        using var bobAgent = BearerClient(app, (await Prompt(bob)).GetProperty("token").GetString()!);
        var a = await Create(aliceAgent, "com.test.same.ownerkey", "Alice 软件");
        var b = await Create(bobAgent, "com.test.same.ownerkey", "Bob 软件");
        var aid = a.GetProperty("id").GetString()!;
        var bid = b.GetProperty("id").GetString()!;
        Assert.NotEqual(aid, bid);
        bob.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", aliceToken);
        using (var mixed = await bob.GetAsync(ApiBase + "/software"))
        {
            await Api.Expect(mixed, HttpStatusCode.OK);
            Assert.Equal(aid, Assert.Single((await Api.Json(mixed)).GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        }
        using (var otherHistory = await aliceAgent.GetAsync($"{ApiBase}/software/{bid}/releases")) await Api.Expect(otherHistory, HttpStatusCode.NotFound);
        using (var otherUpload = await Publish(aliceAgent, bid)) await Api.Expect(otherUpload, HttpStatusCode.NotFound);
        Assert.Empty(Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")));
    }

    [Fact]
    public async Task ConcurrentStableKeyCreationReusesOneSoftwareWithoutOverwritingMetadata()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "agent_concurrent");
        using var agent = BearerClient(app, (await Prompt(owner)).GetProperty("token").GetString()!);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => agent.PostAsJsonAsync(ApiBase + "/software",
            new { softwareKey = index % 2 == 0 ? " COM.TEST.STABLE " : "com.test.stable", name = "原始名称", description = "原始说明" })));
        string id;
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
            Assert.Equal(7, responses.Count(response => response.StatusCode == HttpStatusCode.OK));
            var ids = new List<string>();
            foreach (var response in responses) ids.Add((await Api.Json(response)).GetProperty("id").GetString()!);
            id = Assert.Single(ids.Distinct());
        }
        finally { foreach (var response in responses) response.Dispose(); }
        var reused = await Create(agent, "com.test.stable", "不应覆盖", "不应覆盖说明");
        Assert.Equal(id, reused.GetProperty("id").GetString());
        Assert.Equal("原始名称", reused.GetProperty("name").GetString());
        Assert.Equal("原始说明", reused.GetProperty("description").GetString());
        using var list = await agent.GetAsync(ApiBase + "/software");
        Assert.Single((await Api.Json(list)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task AgentCreationReusesExistingFeedbackBindingEvenWhenIdWasOriginallyRandom()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "agent_reuse");
        var legacy = await Api.CreateSoftware(owner, "既有软件");
        var id = legacy.GetProperty("id").GetString()!;
        using var registration = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/software/feedback-registration",
            new { softwareKey = "com.test.bound", name = "既有软件", softwareId = id });
        var grant = await Api.Json(registration);
        using var feedbackClient = app.CreateClient();
        feedbackClient.DefaultRequestHeaders.Add("X-Software-Registration", grant.GetProperty("registrationToken").GetString());
        await Api.SubmitReceipt(feedbackClient, Api.Draft(id), Api.Token());
        using var agent = BearerClient(app, (await Prompt(owner)).GetProperty("token").GetString()!);
        var reused = await Create(agent, "COM.TEST.BOUND", "不会重命名");
        Assert.Equal(id, reused.GetProperty("id").GetString());
        Assert.Equal("既有软件", reused.GetProperty("name").GetString());
        using var list = await agent.GetAsync(ApiBase + "/software");
        Assert.Single((await Api.Json(list)).GetProperty("items").EnumerateArray());

        using var pending = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/software/feedback-registration", new { softwareKey = "com.test.notcreated", name = "待创建" });
        var expectedId = (await Api.Json(pending)).GetProperty("softwareId").GetString();
        var created = await Create(agent, "com.test.notcreated");
        Assert.Equal(expectedId, created.GetProperty("id").GetString());
    }

    [Fact]
    public async Task SoftwareRemainsUnlistedUntilValidPackageIsPublishedAndFailuresLeaveNoFiles()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "agent_upload");
        using var agent = BearerClient(app, (await Prompt(owner)).GetProperty("token").GetString()!);
        using var anonymous = app.CreateClient();
        var software = await Create(agent, "com.test.agent.upload");
        var id = software.GetProperty("id").GetString()!;
        Assert.False(software.GetProperty("isListed").GetBoolean());
        using (var market = await anonymous.GetAsync("/api/v1/distribution/market")) Assert.Empty((await Api.Json(market)).GetProperty("items").EnumerateArray());
        using (var invalid = await Publish(agent, id, name: "bad.html")) await Api.Expect(invalid, HttpStatusCode.BadRequest);
        using (var empty = await Publish(agent, id, package: new ByteArrayContent([]))) await Api.Expect(empty, HttpStatusCode.BadRequest);
        using (var oversized = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}/software/{id}/releases") { Content = new StringContent("") })
        {
            oversized.Content.Headers.ContentLength = 1024L * 1024 * 1024 + 65537;
            using var response = await agent.SendAsync(oversized);
            await Api.Expect(response, HttpStatusCode.RequestEntityTooLarge);
        }
        using (var truncated = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}/software/{id}/releases")
        {
            Content = new StringContent("--cut\r\nContent-Disposition: form-data; name=\"version\"\r\n\r\n1.0.0\r\n--cut\r\nContent-Disposition: form-data; name=\"package\"; filename=\"app.zip\"\r\n\r\npartial")
        })
        {
            truncated.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=cut");
            using var response = await agent.SendAsync(truncated);
            await Api.Expect(response, HttpStatusCode.BadRequest);
        }
        Assert.Empty(Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")));
        using (var market = await anonymous.GetAsync("/api/v1/distribution/market")) Assert.Empty((await Api.Json(market)).GetProperty("items").EnumerateArray());
        using (var published = await Publish(agent, id)) await Api.Expect(published, HttpStatusCode.Created);
        using (var duplicate = await Publish(agent, id)) await Api.Expect(duplicate, HttpStatusCode.Conflict);
        Assert.Single(Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")));
        using var history = await agent.GetAsync($"{ApiBase}/software/{id}/releases");
        await Api.Expect(history, HttpStatusCode.OK);
        var release = Assert.Single((await Api.Json(history)).GetProperty("items").EnumerateArray());
        using (var download = await anonymous.GetAsync(release.GetProperty("downloadUrl").GetString()))
        {
            await Api.Expect(download, HttpStatusCode.OK);
            Assert.Equal("agent package", await download.Content.ReadAsStringAsync());
        }
        using var visible = await anonymous.GetAsync("/api/v1/distribution/market");
        Assert.Equal(id, Assert.Single((await Api.Json(visible)).GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
    }

    [Fact]
    public async Task ExpiryAndPasswordChangeInvalidatePublishingGrants()
    {
        var clock = new ControlledClock(DateTimeOffset.UtcNow);
        using var app = new TestApp(timeProvider: clock);
        using var owner = await Api.Register(app, "agent_expiry");
        using var agent = BearerClient(app, (await Prompt(owner)).GetProperty("token").GetString()!);
        using (var valid = await agent.GetAsync(ApiBase + "/software")) await Api.Expect(valid, HttpStatusCode.OK);
        clock.Advance(TimeSpan.FromMinutes(30));
        using (var expired = await agent.GetAsync(ApiBase + "/software")) await Api.Expect(expired, HttpStatusCode.Unauthorized);
        using var current = BearerClient(app, (await Prompt(owner)).GetProperty("token").GetString()!);
        using (var valid = await current.GetAsync(ApiBase + "/software")) await Api.Expect(valid, HttpStatusCode.OK);
        using (var change = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/account/change-password", new { currentPassword = Api.Password, newPassword = "updated" })) await Api.Expect(change, HttpStatusCode.NoContent);
        using (var revoked = await current.GetAsync(ApiBase + "/software")) await Api.Expect(revoked, HttpStatusCode.Unauthorized);
        using var renewed = BearerClient(app, (await Prompt(owner)).GetProperty("token").GetString()!);
        using var newSession = await renewed.GetAsync(ApiBase + "/software");
        await Api.Expect(newSession, HttpStatusCode.OK);
    }

    [Fact]
    public async Task AuthorizedUploadCanFinishAfterGrantExpiryButNextRequestIsRejected()
    {
        var clock = new ControlledClock(DateTimeOffset.UtcNow);
        using var app = new TestApp(timeProvider: clock);
        using var owner = await Api.Register(app, "agent_long_upload");
        using var agent = BearerClient(app, (await Prompt(owner)).GetProperty("token").GetString()!);
        var id = (await Create(agent, "com.test.long.upload")).GetProperty("id").GetString()!;
        var authenticated = clock.NotifyNextRead();
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var upload = Publish(agent, id, package: new DelayedPackageContent(releaseBody.Task));
        try
        {
            await authenticated.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(upload.IsCompleted);
            clock.Advance(TimeSpan.FromMinutes(31));
        }
        finally { releaseBody.TrySetResult(); }
        using (var response = await upload) await Api.Expect(response, HttpStatusCode.Created);
        using var expired = await agent.GetAsync(ApiBase + "/software");
        await Api.Expect(expired, HttpStatusCode.Unauthorized);
        Assert.Single(Directory.GetFiles(Path.Combine(app.DataDirectory, "packages")));
    }

    [Fact]
    public async Task UnexpiredGrantSurvivesServerRestartWithoutReissuingCredentials()
    {
        using var first = new TestApp();
        using var owner = await Api.Register(first, "agent_restart");
        var token = (await Prompt(owner)).GetProperty("token").GetString()!;
        using var agent = BearerClient(first, token);
        var id = (await Create(agent, "com.test.agent.restart")).GetProperty("id").GetString();
        first.Factory.Dispose();
        using var restarted = new TestApp(first.DataDirectory);
        using var reconnected = BearerClient(restarted, token);
        using var list = await reconnected.GetAsync(ApiBase + "/software");
        await Api.Expect(list, HttpStatusCode.OK);
        Assert.Equal(id, Assert.Single((await Api.Json(list)).GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
    }

    private static async Task<JsonElement> Prompt(HttpClient owner)
    {
        using var response = await Api.Mutate(owner, HttpMethod.Post, PromptPath);
        await Api.Expect(response, HttpStatusCode.OK);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await Api.Json(response);
    }

    private static HttpClient BearerClient(TestApp app, string token)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<JsonElement> Create(HttpClient agent, string key, string name = "Agent 软件", string? description = null)
    {
        using var response = await agent.PostAsJsonAsync(ApiBase + "/software", new { softwareKey = key, name, description });
        await Api.Expect(response, HttpStatusCode.OK, HttpStatusCode.Created);
        return await Api.Json(response);
    }

    private static async Task<HttpResponseMessage> Publish(HttpClient agent, string id, string version = "1.0.0", HttpContent? package = null, string name = "agent.zip")
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(version), "version");
        form.Add(package ?? new ByteArrayContent(Encoding.UTF8.GetBytes("agent package")), "package", name);
        return await agent.PostAsync($"{ApiBase}/software/{id}/releases", form);
    }

    private sealed class ControlledClock(DateTimeOffset initial) : TimeProvider
    {
        private long ticks = initial.UtcTicks;
        private TaskCompletionSource? nextRead;
        public override DateTimeOffset GetUtcNow()
        {
            var now = new DateTimeOffset(Interlocked.Read(ref ticks), TimeSpan.Zero);
            Interlocked.Exchange(ref nextRead, null)?.TrySetResult();
            return now;
        }
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
        public Task NotifyNextRead()
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref nextRead, completion);
            return completion.Task;
        }
    }

    private sealed class DelayedPackageContent(Task release) : HttpContent
    {
        private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("slow agent package");
        protected override bool TryComputeLength(out long length) { length = Bytes.Length; return true; }
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await release;
            await stream.WriteAsync(Bytes);
        }
    }

    private sealed class UnknownLengthJsonContent : HttpContent
    {
        private readonly byte[] bytes;
        public UnknownLengthJsonContent(string json)
        {
            bytes = Encoding.UTF8.GetBytes(json);
            Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) => await stream.WriteAsync(bytes);
    }
}
