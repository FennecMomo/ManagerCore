using System.Net;
using Xunit;

namespace ManagerCore.Tests;

public sealed class StaticAssetsTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/app.js?v=0.8.1")]
    [InlineData("/styles.css?v=0.8.1")]
    public async Task FrontendAssetsRevalidateInsteadOfKeepingStaleCodeAfterAnUpgrade(string path)
    {
        using var app = new TestApp();
        using var client = app.CreateClient();
        using var first = await client.GetAsync(path);
        await Api.Expect(first, HttpStatusCode.OK);
        Assert.True(first.Headers.CacheControl?.NoCache);
        Assert.NotNull(first.Headers.ETag);
        using var cached = new HttpRequestMessage(HttpMethod.Get, path);
        cached.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var revalidated = await client.SendAsync(cached);
        await Api.Expect(revalidated, HttpStatusCode.NotModified);
        Assert.True(revalidated.Headers.CacheControl?.NoCache);
        using var outdated = new HttpRequestMessage(HttpMethod.Get, path);
        outdated.Headers.IfNoneMatch.ParseAdd("\"an-older-release\"");
        using var refreshed = await client.SendAsync(outdated);
        await Api.Expect(refreshed, HttpStatusCode.OK);
        Assert.Equal(first.Headers.ETag, refreshed.Headers.ETag);
        Assert.Equal(await first.Content.ReadAsByteArrayAsync(), await refreshed.Content.ReadAsByteArrayAsync());
    }
}
