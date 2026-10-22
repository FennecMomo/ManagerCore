using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ManagerCore.Server.Platform;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ManagerCore.Tests;

public sealed class DeveloperProfileTests
{
    private const string Account = "/api/v1/account";
    private const int MaxAvatarBytes = 5 * 1024 * 1024;
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGO8JCfCwMDAxAAGAA0YAQjkqP2IAAAAAElFTkSuQmCC");
    private static readonly byte[] ReplacementPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGMUMTrBwMDAxAAGAAweARLKlFvSAAAAAElFTkSuQmCC");

    [Fact]
    public async Task LegacyIdentityWithoutProfileFallsBackAndReadsDoNotCreateProfileRows()
    {
        using var app = new TestApp();
        string ownerId;
        using (var scope = app.Factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = new IdentityUser("profile_legacy");
            Assert.True((await users.CreateAsync(user, Api.Password)).Succeeded);
            ownerId = user.Id;
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            Assert.Equal(0, await db.DeveloperProfiles.CountAsync());
            Assert.NotEqual(db.Model.FindEntityType(typeof(IdentityUser))!.GetTableName(),
                db.Model.GetEntityTypes().Single(x => x.ClrType.Name == "DeveloperProfile").GetTableName());
        }
        using var owner = app.CreateClient();
        using (var login = await owner.PostAsJsonAsync(Account + "/login", new { username = "profile_legacy", password = Api.Password }))
            await Api.Expect(login, HttpStatusCode.OK);
        for (var index = 0; index < 3; index++)
        {
            var me = await Me(owner);
            Assert.Equal(ownerId, Text(me, "id"));
            Assert.Equal("profile_legacy", Text(me, "displayName"));
            foreach (var field in new[] { "nickname", "bio", "contactEmail", "website" }) Assert.Equal("", Text(me, field));
            Assert.Equal(JsonValueKind.Null, me.GetProperty("avatarUrl").ValueKind);
        }
        using (var scope = app.Factory.Services.CreateScope())
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().DeveloperProfiles.CountAsync());
        using var anonymous = app.CreateClient();
        using var missing = await anonymous.GetAsync($"/api/v1/developers/{ownerId}/avatar?v=old");
        await Api.Expect(missing, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ProfilesIgnoreInjectedOwnerAndDoNotAlterAnotherAccountOrIdentityFields()
    {
        using var app = new TestApp();
        using var alice = await Api.Register(app, "profile_alice");
        using var bob = await Api.Register(app, "profile_bob");
        var aliceId = Text(await Me(alice), "id");
        var bobId = Text(await Me(bob), "id");
        await SetProfile(bob, new { nickname = "Bob 昵称", bio = "Bob 简介", contactEmail = "Bob 联系方式", website = "" });
        var updated = await SetProfile(alice, new
        {
            ownerId = bobId, id = bobId, username = "profile_bob", nickname = " Alice 昵称 ", bio = " Alice 简介 ",
            contactEmail = " 不是邮件地址，只是联系文本 ", website = " http://intranet:8080/ "
        });
        Assert.Equal(aliceId, Text(updated, "id"));
        Assert.Equal("profile_alice", Text(updated, "username"));
        Assert.Equal("Alice 昵称", Text(updated, "nickname"));
        Assert.Equal("Alice 昵称", Text(updated, "displayName"));
        Assert.Equal("Alice 简介", Text(updated, "bio"));
        Assert.Equal("不是邮件地址，只是联系文本", Text(updated, "contactEmail"));
        Assert.Equal("http://intranet:8080/", Text(updated, "website"));
        Assert.Equal("Bob 昵称", Text(await Me(bob), "nickname"));
        Assert.Equal("Bob 联系方式", Text(await Me(bob), "contactEmail"));
        using var scope = app.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        Assert.Equal(2, await db.DeveloperProfiles.CountAsync());
        var identity = await db.Users.AsNoTracking().SingleAsync(x => x.Id == aliceId);
        Assert.Equal("profile_alice", identity.UserName);
        Assert.Equal("PROFILE_ALICE", identity.NormalizedUserName);
        Assert.Null(identity.Email);
    }

    [Fact]
    public async Task EmptyNicknameFallsBackWithoutRenamingLoginAndEmailIsPlainText()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_fallback");
        await SetProfile(owner, new { nickname = "曾用昵称", bio = "", contactEmail = "", website = "" });
        var cleared = await SetProfile(owner, new { nickname = "  ", bio = "介绍", contactEmail = "联系我：群号 123", website = "  " });
        Assert.Equal("", Text(cleared, "nickname"));
        Assert.Equal("profile_fallback", Text(cleared, "displayName"));
        Assert.Equal("联系我：群号 123", Text(cleared, "contactEmail"));
        Assert.Equal("", Text(cleared, "website"));
        using (var logout = await owner.PostAsync(Account + "/logout", null)) await Api.Expect(logout, HttpStatusCode.NoContent);
        using (var login = await owner.PostAsJsonAsync(Account + "/login", new { username = "profile_fallback", password = Api.Password }))
            await Api.Expect(login, HttpStatusCode.OK);
        Assert.Equal("介绍", Text(await Me(owner), "bio"));
    }

    [Theory]
    [InlineData("PATCH")]
    [InlineData("POST")]
    [InlineData("DELETE")]
    public async Task AnonymousProfileAndAvatarWritesRequireLoginBeforeBodyValidation(string method)
    {
        using var app = new TestApp();
        using var anonymous = app.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), Account + (method == "PATCH" ? "/profile" : "/avatar"));
        if (method != "DELETE") request.Content = new StringContent("malformed body", Encoding.UTF8, method == "PATCH" ? "application/json" : "text/plain");
        using var response = await anonymous.SendAsync(request);
        await Api.Expect(response, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ProfileFieldLimitsAreInclusiveAndDoNotRequireEmailValidationOrCsrf()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_limits");
        var website = "https://example.invalid/" + new string('a', 500 - "https://example.invalid/".Length);
        var profile = await SetProfile(owner, new { nickname = new string('n', 40), bio = new string('b', 500), contactEmail = new string('c', 200), website });
        Assert.Equal(40, Text(profile, "nickname").Length);
        Assert.Equal(500, Text(profile, "bio").Length);
        Assert.Equal(200, Text(profile, "contactEmail").Length);
        Assert.Equal(website, Text(profile, "website"));
    }

    [Theory]
    [InlineData("nickname", 41)]
    [InlineData("bio", 501)]
    [InlineData("contactEmail", 201)]
    [InlineData("website", 501)]
    public async Task OversizedProfileFieldsAreRejectedWithoutChangingSavedData(string field, int length)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_oversized");
        var baseline = await SetProfile(owner, Profile());
        var input = new Dictionary<string, string> { ["nickname"] = "保留昵称", ["bio"] = "保留简介", ["contactEmail"] = "保留联系", ["website"] = "http://intranet:8080/" };
        input[field] = field == "website" ? "https://example.invalid/" + new string('a', length - "https://example.invalid/".Length) : new string('x', length);
        using var response = await Api.Mutate(owner, HttpMethod.Patch, Account + "/profile", input);
        await Api.Expect(response, HttpStatusCode.BadRequest);
        Assert.Equal(baseline.GetRawText(), (await Me(owner)).GetRawText());
    }

    [Theory]
    [InlineData("/relative")]
    [InlineData("example.com")]
    [InlineData("ftp://example.invalid/file")]
    [InlineData("javascript:alert(1)")]
    public async Task WebsiteMustBeEmptyOrAnAbsoluteHttpAddressAndFailuresDoNotSave(string website)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_website");
        var baseline = await SetProfile(owner, Profile());
        using var response = await Api.Mutate(owner, HttpMethod.Patch, Account + "/profile", new { nickname = "不应写入", bio = "", contactEmail = "", website });
        await Api.Expect(response, HttpStatusCode.BadRequest);
        Assert.Equal(baseline.GetRawText(), (await Me(owner)).GetRawText());
    }

    public static IEnumerable<object[]> Images()
    {
        yield return ["image/png", Png];
        yield return ["image/jpeg", Convert.FromBase64String("/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAACAAIDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFQEBAQAAAAAAAAAAAAAAAAAABQf/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwCSAAKi/9k=")];
        var gif = Convert.FromBase64String("R0lGODdhAgACAIEAANIeFAAAAAAAAAAAACwAAAAAAgACAAAIBgABCAQQEAA7");
        yield return ["image/gif", gif];
        var gif89 = gif.ToArray(); Encoding.ASCII.GetBytes("GIF89a").CopyTo(gif89, 0);
        yield return ["image/gif", gif89];
        yield return ["image/webp", Convert.FromBase64String("UklGRjwAAABXRUJQVlA4IDAAAADwAQCdASoCAAIAAUAmJaACdLoB+AAF9AAA/vFNr/yC5YXXI1/79pe9APegH+iwAAA=")];
    }

    [Theory]
    [MemberData(nameof(Images))]
    public async Task AvatarFormatComesFromImageBytesAndIsPubliclyRetrievable(string mime, byte[] image)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_image");
        using var anonymous = app.CreateClient();
        using var uploaded = await UploadAvatar(owner, image, fileName: "upload.bin", mime: "application/octet-stream");
        await Api.Expect(uploaded, HttpStatusCode.OK);
        var me = await Api.Json(uploaded); AssertCompleteMe(me);
        var avatarUrl = Text(me, "avatarUrl");
        Assert.Contains("/api/v1/developers/" + Text(me, "id") + "/avatar?v=", avatarUrl);
        using var avatar = await anonymous.GetAsync(avatarUrl);
        await Api.Expect(avatar, HttpStatusCode.OK);
        Assert.Equal(mime, avatar.Content.Headers.ContentType?.MediaType);
        Assert.Equal(image, await avatar.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task AvatarReplacementChangesRevisionMarketUsesProfileAndDeletionIsIdempotent()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_market");
        using var other = await Api.Register(app, "profile_market_other");
        using var anonymous = app.CreateClient();
        var softwareId = Text(await Api.CreateSoftware(owner, "展示开发者的软件"), "id");
        using (var release = await owner.PostAsJsonAsync($"/api/v1/distribution/software/{softwareId}/links", new { version = "1.0.0", url = "http://intranet:8080" }))
            await Api.Expect(release, HttpStatusCode.Created);
        var profile = await SetProfile(owner, Profile());
        var otherId = Text(await Me(other), "id");
        using var firstUpload = await UploadAvatar(owner, Png, injectedOwner: otherId);
        await Api.Expect(firstUpload, HttpStatusCode.OK);
        var firstUrl = Text(await Api.Json(firstUpload), "avatarUrl");
        var market = await MarketItem(anonymous, softwareId);
        Assert.Equal("保留昵称", Text(market, "publisher"));
        Assert.Equal(Text(profile, "id"), Text(market, "publisherId"));
        Assert.Equal(firstUrl, Text(market, "publisherAvatarUrl"));
        Assert.Equal(JsonValueKind.Null, (await Me(other)).GetProperty("avatarUrl").ValueKind);
        using (var replacement = await UploadAvatar(owner, ReplacementPng))
        {
            await Api.Expect(replacement, HttpStatusCode.OK);
            var nextUrl = Text(await Api.Json(replacement), "avatarUrl");
            Assert.NotEqual(firstUrl, nextUrl);
            using var image = await anonymous.GetAsync(nextUrl);
            await Api.Expect(image, HttpStatusCode.OK);
            Assert.Equal(ReplacementPng, await image.Content.ReadAsByteArrayAsync());
            Assert.Equal(nextUrl, Text(await MarketItem(anonymous, softwareId), "publisherAvatarUrl"));
        }
        for (var index = 0; index < 2; index++)
        {
            using var deletion = await owner.DeleteAsync(Account + "/avatar");
            await Api.Expect(deletion, HttpStatusCode.OK);
            var me = await Api.Json(deletion); AssertCompleteMe(me);
            Assert.Equal(JsonValueKind.Null, me.GetProperty("avatarUrl").ValueKind);
            Assert.Equal("保留昵称", Text(me, "nickname"));
        }
        using (var removed = await anonymous.GetAsync(firstUrl)) await Api.Expect(removed, HttpStatusCode.NotFound);
        Assert.Equal(JsonValueKind.Null, (await MarketItem(anonymous, softwareId)).GetProperty("publisherAvatarUrl").ValueKind);
        await SetProfile(owner, new { nickname = "", bio = "", contactEmail = "", website = "" });
        Assert.Equal("profile_market", Text(await MarketItem(anonymous, softwareId), "publisher"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'></svg>")]
    [InlineData("<html>not an image</html>")]
    [InlineData("RIFF0000BAD!")]
    public async Task InvalidAvatarBytesCannotReplaceTheExistingAvatar(string input)
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_invalid_image");
        using var initial = await UploadAvatar(owner, Png);
        await Api.Expect(initial, HttpStatusCode.OK);
        var baseline = await Me(owner);
        using var invalid = await UploadAvatar(owner, Encoding.UTF8.GetBytes(input), fileName: "claim.png", mime: "image/png");
        await Api.Expect(invalid, HttpStatusCode.BadRequest);
        Assert.Equal(baseline.GetRawText(), (await Me(owner)).GetRawText());
        using var original = await owner.GetAsync(Text(baseline, "avatarUrl"));
        Assert.Equal(Png, await original.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task AvatarBodyAndFormFailuresLeaveProfileAndImageUnchanged()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_bad_forms");
        await SetProfile(owner, Profile());
        using (var initial = await UploadAvatar(owner, Png)) await Api.Expect(initial, HttpStatusCode.OK);
        var baseline = await Me(owner);
        using (var missingBody = await owner.PostAsync(Account + "/avatar", null)) await Api.Expect(missingBody, HttpStatusCode.UnsupportedMediaType);
        using (var text = new StringContent("not multipart"))
        using (var unsupported = await owner.PostAsync(Account + "/avatar", text)) await Api.Expect(unsupported, HttpStatusCode.UnsupportedMediaType);
        using (var empty = new MultipartFormDataContent())
        using (var missing = await owner.PostAsync(Account + "/avatar", empty)) await Api.Expect(missing, HttpStatusCode.BadRequest);
        using (var wrong = new MultipartFormDataContent())
        {
            wrong.Add(new ByteArrayContent(Png), "wrongField", "avatar.png");
            using var response = await owner.PostAsync(Account + "/avatar", wrong);
            await Api.Expect(response, HttpStatusCode.BadRequest);
        }
        using (var duplicate = new MultipartFormDataContent())
        {
            duplicate.Add(new ByteArrayContent(Png), "avatar", "one.png");
            duplicate.Add(new ByteArrayContent(ReplacementPng), "avatar", "two.png");
            using var response = await owner.PostAsync(Account + "/avatar", duplicate);
            await Api.Expect(response, HttpStatusCode.BadRequest);
        }
        using (var malformed = new StringContent("--cut\r\nContent-Disposition: form-data; name=\"avatar\"; filename=\"image.png\"\r\n\r\npartial"))
        {
            malformed.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=cut");
            using var response = await owner.PostAsync(Account + "/avatar", malformed);
            await Api.Expect(response, HttpStatusCode.BadRequest);
        }
        Assert.Equal(baseline.GetRawText(), (await Me(owner)).GetRawText());
    }

    [Fact]
    public async Task FiveMiBAvatarIsAcceptedAndOneByteOverIsRejectedWithoutMutation()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_image_size");
        var maximum = new byte[MaxAvatarBytes]; Png.CopyTo(maximum, 0);
        using (var accepted = await UploadAvatar(owner, maximum)) await Api.Expect(accepted, HttpStatusCode.OK);
        var baseline = await Me(owner);
        using (var image = await owner.GetAsync(Text(baseline, "avatarUrl"))) Assert.Equal(maximum, await image.Content.ReadAsByteArrayAsync());
        var tooLarge = new byte[MaxAvatarBytes + 1]; Png.CopyTo(tooLarge, 0);
        using (var rejected = await UploadAvatar(owner, tooLarge)) await Api.Expect(rejected, HttpStatusCode.RequestEntityTooLarge);
        Assert.Equal(baseline.GetRawText(), (await Me(owner)).GetRawText());
    }

    [Fact]
    public async Task MissingOrMalformedProfileBodyDoesNotWriteAndNeedsNoCsrfHandshake()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_missing_body");
        var baseline = await SetProfile(owner, Profile());
        using (var missing = await owner.PatchAsync(Account + "/profile", null)) await Api.Expect(missing, HttpStatusCode.BadRequest);
        using (var malformed = new StringContent("{invalid", Encoding.UTF8, "application/json"))
        using (var rejected = await owner.PatchAsync(Account + "/profile", malformed)) await Api.Expect(rejected, HttpStatusCode.BadRequest);
        Assert.Equal(baseline.GetRawText(), (await Me(owner)).GetRawText());
    }

    [Fact]
    public async Task ConcurrentFirstProfileAndAvatarWritesKeepBothValuesInOneOwnerRow()
    {
        using var app = new TestApp();
        using var owner = await Api.Register(app, "profile_concurrent");
        var text = Api.Mutate(owner, HttpMethod.Patch, Account + "/profile", Profile());
        var image = UploadAvatar(owner, Png);
        var responses = await Task.WhenAll(text, image);
        try { foreach (var response in responses) await Api.Expect(response, HttpStatusCode.OK); }
        finally { foreach (var response in responses) response.Dispose(); }
        var me = await Me(owner);
        Assert.Equal("保留昵称", Text(me, "nickname"));
        Assert.Equal("保留简介", Text(me, "bio"));
        using var avatar = await owner.GetAsync(Text(me, "avatarUrl"));
        Assert.Equal(Png, await avatar.Content.ReadAsByteArrayAsync());
        using var scope = app.Factory.Services.CreateScope();
        var profiles = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().DeveloperProfiles.ToArrayAsync();
        var row = Assert.Single(profiles);
        Assert.Equal(Text(me, "id"), row.OwnerId);
        Assert.Equal(Png, row.AvatarData);
    }

    [Fact]
    public async Task ProfileAndAvatarPersistAcrossRestartWithoutChangingSoftwareLoginOrPermanentAgentConnection()
    {
        using var first = new TestApp();
        using var owner = await Api.Register(first, "profile_restart");
        var ownerId = Text(await Me(owner), "id");
        var softwareId = Text(await Api.CreateSoftware(owner, "资料变更前的软件"), "id");
        using var issued = await owner.PostAsync("/api/v1/browser/agent-publish/prompt", null);
        await Api.Expect(issued, HttpStatusCode.OK);
        var token = Text(await Api.Json(issued), "token");
        string passwordHash;
        string? stamp;
        using (var scope = first.Factory.Services.CreateScope())
        {
            var identity = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Users.AsNoTracking().SingleAsync(x => x.Id == ownerId);
            passwordHash = identity.PasswordHash!; stamp = identity.SecurityStamp;
        }
        await SetProfile(owner, Profile());
        using (var upload = await UploadAvatar(owner, Png)) await Api.Expect(upload, HttpStatusCode.OK);
        var beforeRestart = await Me(owner);
        first.Factory.Dispose();
        using var restarted = new TestApp(first.DataDirectory);
        using var loggedIn = restarted.CreateClient();
        using (var login = await loggedIn.PostAsJsonAsync(Account + "/login", new { username = "profile_restart", password = Api.Password }))
            await Api.Expect(login, HttpStatusCode.OK);
        var restored = await Me(loggedIn);
        Assert.Equal(beforeRestart.GetRawText(), restored.GetRawText());
        using var anonymous = restarted.CreateClient();
        using (var avatar = await anonymous.GetAsync(Text(restored, "avatarUrl")))
        {
            await Api.Expect(avatar, HttpStatusCode.OK);
            Assert.Equal(Png, await avatar.Content.ReadAsByteArrayAsync());
        }
        using var agent = restarted.CreateClient();
        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using (var list = await agent.GetAsync("/api/v1/agent/publish/software"))
        {
            await Api.Expect(list, HttpStatusCode.OK);
            Assert.Equal(softwareId, Text(Assert.Single((await Api.Json(list)).GetProperty("items").EnumerateArray()), "id"));
        }
        using (var published = await agent.PostAsJsonAsync($"/api/v1/agent/publish/software/{softwareId}/links", new { version = "1.0.0", url = "http://intranet:8080" }))
            await Api.Expect(published, HttpStatusCode.Created);
        using var scopeAfter = restarted.Factory.Services.CreateScope();
        var db = scopeAfter.ServiceProvider.GetRequiredService<PlatformDbContext>();
        Assert.Equal(ownerId, (await db.Software.AsNoTracking().SingleAsync(x => x.Id == Guid.Parse(softwareId))).OwnerId);
        var identityAfter = await db.Users.AsNoTracking().SingleAsync(x => x.Id == ownerId);
        Assert.Equal("profile_restart", identityAfter.UserName);
        Assert.True(passwordHash == identityAfter.PasswordHash, "资料编辑不得修改登录密码凭据。");
        Assert.True(stamp == identityAfter.SecurityStamp, "资料编辑不得改变 Identity安全戳。");
    }

    private static object Profile() => new { nickname = "保留昵称", bio = "保留简介", contactEmail = "保留联系", website = "http://intranet:8080/" };
    private static string Text(JsonElement value, string name) => value.GetProperty(name).GetString()!;

    private static void AssertCompleteMe(JsonElement me)
    {
        foreach (var field in new[] { "id", "username", "nickname", "displayName", "bio", "contactEmail", "website" }) Assert.Equal(JsonValueKind.String, me.GetProperty(field).ValueKind);
        Assert.True(me.GetProperty("avatarUrl").ValueKind is JsonValueKind.Null or JsonValueKind.String);
    }

    private static async Task<JsonElement> Me(HttpClient owner)
    {
        using var response = await owner.GetAsync(Account + "/me");
        await Api.Expect(response, HttpStatusCode.OK);
        var me = await Api.Json(response); AssertCompleteMe(me); return me;
    }

    private static async Task<JsonElement> SetProfile(HttpClient owner, object input)
    {
        using var response = await Api.Mutate(owner, HttpMethod.Patch, Account + "/profile", input);
        await Api.Expect(response, HttpStatusCode.OK);
        var me = await Api.Json(response); AssertCompleteMe(me); return me;
    }

    private static async Task<HttpResponseMessage> UploadAvatar(HttpClient owner, byte[] bytes, string fileName = "avatar.png", string mime = "image/png", string? injectedOwner = null)
    {
        using var form = new MultipartFormDataContent();
        if (injectedOwner is not null) form.Add(new StringContent(injectedOwner), "ownerId");
        var content = new ByteArrayContent(bytes); content.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(content, "avatar", fileName);
        return await owner.PostAsync(Account + "/avatar", form);
    }

    private static async Task<JsonElement> MarketItem(HttpClient client, string id)
    {
        using var response = await client.GetAsync("/api/v1/distribution/market");
        await Api.Expect(response, HttpStatusCode.OK);
        return (await Api.Json(response)).GetProperty("items").EnumerateArray().Single(x => Text(x, "id") == id);
    }
}
