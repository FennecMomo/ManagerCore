using System.Net;
using Microsoft.Net.Http.Headers;
using Xunit;

namespace ManagerCore.Tests;

public sealed class PersistentLoginTests
{
    [Fact]
    public async Task RegistrationAndLoginIssueThirtyDayHostOnlyCookiesThatSurviveRestartAndLogoutClearsThem()
    {
        using var first = new TestApp();
        var cookies = new CookieContainer();
        using var client = first.CreateClient(cookies);
        var beforeRegistration = DateTimeOffset.UtcNow;
        using (var register = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/register", new { username = "persistent_owner", password = Api.Password }))
        {
            await Api.Expect(register, HttpStatusCode.Created);
            AssertPersistentSessionCookie(register, beforeRegistration);
        }
        using (var registeredMe = await client.GetAsync("/api/v1/account/me")) await Api.Expect(registeredMe, HttpStatusCode.OK);
        using (var otherPort = await client.GetAsync("http://localhost:80/api/v1/account/me")) await Api.Expect(otherPort, HttpStatusCode.OK);
        using (var otherHost = await client.GetAsync("http://another.example/api/v1/account/me")) await Api.Expect(otherHost, HttpStatusCode.Unauthorized);
        using (var logout = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/logout"))
        {
            await Api.Expect(logout, HttpStatusCode.NoContent);
            AssertExpiredSessionCookie(logout);
        }
        using (var signedOut = await client.GetAsync("/api/v1/account/me")) await Api.Expect(signedOut, HttpStatusCode.Unauthorized);
        var beforeLogin = DateTimeOffset.UtcNow;
        using (var login = await Api.Mutate(client, HttpMethod.Post, "/api/v1/account/login", new { username = "persistent_owner", password = Api.Password }))
        {
            await Api.Expect(login, HttpStatusCode.OK);
            AssertPersistentSessionCookie(login, beforeLogin);
        }
        Assert.Contains(cookies.GetCookies(new Uri("http://localhost")).Cast<Cookie>(), cookie => cookie.Name == "ManagerCore.Session");

        first.Factory.Dispose();
        using var restarted = new TestApp(first.DataDirectory);
        using var next = restarted.CreateClient(cookies);
        using (var restored = await next.GetAsync("/api/v1/account/me"))
        {
            await Api.Expect(restored, HttpStatusCode.OK);
            Assert.Equal("persistent_owner", (await Api.Json(restored)).GetProperty("username").GetString());
        }
        using (var logout = await Api.Mutate(next, HttpMethod.Post, "/api/v1/account/logout"))
        {
            await Api.Expect(logout, HttpStatusCode.NoContent);
            AssertExpiredSessionCookie(logout);
        }
        using (var afterLogout = await next.GetAsync("/api/v1/account/me")) await Api.Expect(afterLogout, HttpStatusCode.Unauthorized);
        Assert.DoesNotContain(cookies.GetCookies(new Uri("http://localhost")).Cast<Cookie>(), cookie => cookie.Name == "ManagerCore.Session");
    }

    private static SetCookieHeaderValue SessionCookie(HttpResponseMessage response) => Assert.Single(
        SetCookieHeaderValue.ParseList(response.Headers.GetValues("Set-Cookie").ToList()),
        cookie => cookie.Name.Equals("ManagerCore.Session", StringComparison.Ordinal));

    private static void AssertPersistentSessionCookie(HttpResponseMessage response, DateTimeOffset beforeRequest)
    {
        var cookie = SessionCookie(response);
        Assert.NotNull(cookie.Expires);
        Assert.InRange(cookie.Expires.Value, beforeRequest.AddDays(30).AddMinutes(-2), DateTimeOffset.UtcNow.AddDays(30).AddMinutes(2));
        Assert.True(cookie.HttpOnly);
        Assert.False(cookie.Domain.HasValue);
        Assert.Equal("/", cookie.Path.Value);
    }

    private static void AssertExpiredSessionCookie(HttpResponseMessage response)
    {
        var cookie = SessionCookie(response);
        Assert.NotNull(cookie.Expires);
        Assert.True(cookie.Expires < DateTimeOffset.UtcNow);
        Assert.False(cookie.Domain.HasValue);
    }
}
