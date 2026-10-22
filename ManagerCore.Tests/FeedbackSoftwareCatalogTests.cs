using System.Net;
using System.Text.Json;
using ManagerCore.Server.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ManagerCore.Tests;

public sealed class FeedbackSoftwareCatalogTests
{
    [Fact]
    public async Task AnonymousCatalogExcludesPrivateAndPausedSoftwareAndRoutesToSelectedOwner()
    {
        using var app = new TestApp();
        using var alice = await Api.Register(app, "catalog_alice");
        using var bob = await Api.Register(app, "catalog_bob");
        var target = (await Api.CreateSoftware(alice, "同名软件")).GetProperty("id").GetGuid();
        var other = (await Api.CreateSoftware(bob, "同名软件")).GetProperty("id").GetGuid();
        var hidden = (await Api.CreateSoftware(alice, "未公开软件")).GetProperty("id").GetGuid();
        await Api.CreateSoftware(alice, "暂停反馈软件", false);
        await using (var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseSqlite("Data Source=" + Path.Combine(app.DataDirectory, "managercore.db")).Options))
        {
            (await db.Software.SingleAsync(x => x.Id == hidden)).IsListed = false;
            var selected = await db.Software.SingleAsync(x => x.Id == target);
            selected.RequiresRegistrationTicket = true; selected.SoftwareKey = "com.test.catalog";
            await db.SaveChangesAsync();
        }
        using var anonymous = app.CreateClient();
        using var response = await anonymous.GetAsync("/api/v1/feedback/software");
        await Api.Expect(response, HttpStatusCode.OK);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var items = (await Api.Json(response)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, items.Length);
        var choice = items.Single(x => x.GetProperty("id").GetGuid() == target);
        Assert.Equal("catalog_alice", choice.GetProperty("publisher").GetString());
        Assert.NotNull(choice.GetProperty("registrationToken").GetString());
        Assert.Contains(items, x => x.GetProperty("id").GetGuid() == other);
        // A catalog capability submits only to this software; it grants no account or feedback access.
        anonymous.DefaultRequestHeaders.Add("X-Software-Registration", choice.GetProperty("registrationToken").GetString());
        var receipt = await Api.SubmitReceipt(anonymous, Api.Draft(target.ToString()), Api.Token(), new Upload("screenshot.png", [137, 80, 78, 71, 13, 10, 26, 10]));
        Assert.Equal(target, receipt.GetProperty("softwareId").GetGuid());
        using (var wrongTarget = await Api.Submit(anonymous, Api.Draft(other.ToString()), Api.Token())) await Api.Expect(wrongTarget, HttpStatusCode.NotFound);
        using (var management = await anonymous.GetAsync("/api/v1/manage/feedback")) await Api.Expect(management, HttpStatusCode.Unauthorized);
        using (var list = await alice.GetAsync("/api/v1/manage/feedback?status=all&softwareId=" + target))
            Assert.Equal(1, (await Api.Json(list)).GetProperty("total").GetInt32());
        using (var list = await bob.GetAsync("/api/v1/manage/feedback?status=all&softwareId=" + other))
            Assert.Equal(0, (await Api.Json(list)).GetProperty("total").GetInt32());
        using var paused = await Api.Mutate(alice, HttpMethod.Patch, "/api/v1/software/" + target, new { name = "同名软件", acceptsFeedback = false });
        await Api.Expect(paused, HttpStatusCode.OK);
        using (var denied = await Api.Submit(anonymous, Api.Draft(target.ToString()), Api.Token())) await Api.Expect(denied, HttpStatusCode.Forbidden);
        using var remaining = await anonymous.GetAsync("/api/v1/feedback/software");
        Assert.Equal(other, Assert.Single((await Api.Json(remaining)).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }
}
