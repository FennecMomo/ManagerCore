using System.Net;
using System.Net.Http.Json;
using Xunit;
using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManagerCore.Tests;

public sealed class AccountAndSoftwareTests
{
    [Fact]
    public async Task ShortNumericPasswordsWorkWithoutLockoutAndOldLockoutsAreCleared()
    {
        using var app = new TestApp();
        using var client = app.CreateClient();
        using (var register = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/register", new { username = "simple_password", password = "1" }))
            await Api.Expect(register, HttpStatusCode.Created);
        using (var change = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/change-password", new { currentPassword = "1", newPassword = "2" }))
            await Api.Expect(change, HttpStatusCode.NoContent);
        using (var logout = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/logout"))
            await Api.Expect(logout, HttpStatusCode.NoContent);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            using var failure = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/login", new { username = "simple_password", password = "wrong" });
            await Api.Expect(failure, HttpStatusCode.Unauthorized);
        }
        using (var login = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/login", new { username = "simple_password", password = "2" }))
            await Api.Expect(login, HttpStatusCode.OK);
        using (var scope = app.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var user = await db.Users.SingleAsync();
            Assert.False(user.LockoutEnabled);
            Assert.Equal(0, user.AccessFailedCount);
            user.LockoutEnabled = true;
            user.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(5);
            user.AccessFailedCount = 5;
            await db.SaveChangesAsync();
        }
        app.Factory.Dispose();
        using var restarted = new TestApp(app.DataDirectory);
        using var fresh = restarted.CreateClient();
        using var restored = await Api.Mutate(fresh, HttpMethod.Post, "/api/v1/account/login", new { username = "simple_password", password = "2" });
        await Api.Expect(restored, HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(129)]
    public async Task EmptyAndOversizedPasswordsAreRejected(int length)
    {
        using var app = new TestApp();
        using var client = app.CreateClient();
        var password = new string('1', length);
        using (var register = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/register", new { username = "invalid_password", password }))
            await Api.Expect(register, HttpStatusCode.BadRequest);
        using var owner = await Api.Register(app, "password_owner");
        using var change = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/account/change-password", new { currentPassword = Api.Password, newPassword = password });
        await Api.Expect(change, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RegisterLoginLogoutAndChangePasswordWorkAcrossRestart()
    {
        using var first = new TestApp();
        using var owner = await Api.Register(first, "publisher_restart");
        var software = await Api.CreateSoftware(owner, "持久化软件");
        var id = software.GetProperty("id").GetString();
        using (var bad = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/account/change-password", new { currentPassword = "wrong", newPassword = "New-ManagerCore!12345" }))
            await Api.Expect(bad, HttpStatusCode.BadRequest);
        using (var change = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/account/change-password", new { currentPassword = Api.Password, newPassword = "New-ManagerCore!12345" }))
            await Api.Expect(change, HttpStatusCode.OK, HttpStatusCode.NoContent);
        using (var logout = await Api.Mutate(owner, HttpMethod.Post, "/api/v1/account/logout"))
            await Api.Expect(logout, HttpStatusCode.OK, HttpStatusCode.NoContent);
        using (var me = await owner.GetAsync("/api/v1/account/me"))
            await Api.Expect(me, HttpStatusCode.Unauthorized);

        first.Factory.Dispose();
        using var restarted = new TestApp(first.DataDirectory);
        using var client = restarted.CreateClient();
        using (var oldPassword = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/login", new { username = "publisher_restart", password = Api.Password }))
            await Api.Expect(oldPassword, HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest);
        using (var login = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/login", new { username = "publisher_restart", password = "New-ManagerCore!12345" }))
            await Api.Expect(login, HttpStatusCode.OK);
        using var list = await client.GetAsync("/api/v1/software");
        await Api.Expect(list, HttpStatusCode.OK);
        Assert.Equal(id, (await Api.Json(list)).GetProperty("items").EnumerateArray().Single().GetProperty("id").GetString());
    }

    [Fact]
    public async Task AccountAndPublisherMutationsRequireCsrfAndAuthentication()
    {
        using var app = new TestApp();
        using var anonymous = app.CreateClient();
        using (var register = await anonymous.PostAsJsonAsync("/api/v1/account/register", new { username = "no_csrf", password = Api.Password }))
            await Api.Expect(register, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized);
        using (var list = await anonymous.GetAsync("/api/v1/software"))
            await Api.Expect(list, HttpStatusCode.Unauthorized);
        using var owner = await Api.Register(app, "publisher_csrf");
        using (var create = await owner.PostAsJsonAsync("/api/v1/software", new { name = "非法写入", description = "", acceptsFeedback = true }))
            await Api.Expect(create, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized);
        using (var logout = await owner.PostAsync("/api/v1/account/logout", null))
            await Api.Expect(logout, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized);
        using var me = await owner.GetAsync("/api/v1/account/me");
        await Api.Expect(me, HttpStatusCode.OK);
    }

    [Fact]
    public async Task SoftwareListAndUpdatesAreIsolatedByOwner()
    {
        using var app = new TestApp();
        using var alice = await Api.Register(app, "publisher_alice");
        using var bob = await Api.Register(app, "publisher_bob");
        var aliceSoftware = await Api.CreateSoftware(alice, "Alice 软件");
        var bobSoftware = await Api.CreateSoftware(bob, "Bob 软件");
        var aliceId = aliceSoftware.GetProperty("id").GetString();
        var bobId = bobSoftware.GetProperty("id").GetString();
        using (var list = await alice.GetAsync("/api/v1/software"))
        {
            await Api.Expect(list, HttpStatusCode.OK);
            var items = (await Api.Json(list)).GetProperty("items").EnumerateArray().ToArray();
            Assert.Single(items);
            Assert.Equal(aliceId, items[0].GetProperty("id").GetString());
        }
        using (var update = await Api.Mutate(alice, HttpMethod.Patch, $"/api/v1/software/{bobId}", new { name = "跨租户修改", description = "", acceptsFeedback = true }))
            await Api.Expect(update, HttpStatusCode.NotFound);
        using (var own = await Api.Mutate(alice, HttpMethod.Patch, $"/api/v1/software/{aliceId}", new { name = "软件已改名", description = "更新描述", acceptsFeedback = false }))
        {
            await Api.Expect(own, HttpStatusCode.OK);
            var updated = await Api.Json(own);
            Assert.Equal(aliceId, updated.GetProperty("id").GetString());
            Assert.Equal("软件已改名", updated.GetProperty("name").GetString());
            Assert.False(updated.GetProperty("acceptsFeedback").GetBoolean());
        }
    }
}
