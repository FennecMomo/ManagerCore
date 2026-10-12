using ManagerCore.Server.Platform;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using System.Text.RegularExpressions;

namespace ManagerCore.Server.Accounts;

public sealed record Credentials(string Username, string Password);
public sealed record PasswordChange(string CurrentPassword, string NewPassword);

public static partial class AccountModule
{
    public static void MapAccounts(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/account");
        group.MapGet("/csrf", (HttpContext http, IAntiforgery antiforgery) => Results.Ok(new { token = antiforgery.GetAndStoreTokens(http).RequestToken }));
        group.MapGet("/me", (HttpContext http) => http.User.Identity?.IsAuthenticated == true ? Results.Ok(new { id = http.User.OwnerId(), username = http.User.Identity.Name }) : Results.Unauthorized());
        group.MapPost("/register", async (Credentials input, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn) =>
        {
            if (input.Username is null || !UsernamePattern().IsMatch(input.Username)) return Api.Error(400, "用户名须为 3–32 个字母、数字或下划线。 ");
            if (input.Password is null || input.Password.Length > 128) return Api.Error(400, "密码长度无效。");
            var user = new IdentityUser(input.Username);
            var result = await users.CreateAsync(user, input.Password);
            if (!result.Succeeded) return Api.Error(400, IdentityError(result));
            await signIn.SignInAsync(user, false);
            return Results.Created("/api/v1/account/me", new { id = user.Id, username = user.UserName });
        }).Csrf().RequireRateLimiting("account");
        group.MapPost("/login", async (Credentials input, SignInManager<IdentityUser> signIn) =>
        {
            if (string.IsNullOrWhiteSpace(input.Username) || input.Password is null || input.Password.Length > 128) return Api.Error(400, "请填写用户名和密码。");
            var result = await signIn.PasswordSignInAsync(input.Username, input.Password, false, true);
            return result.Succeeded ? Results.Ok(new { username = input.Username }) : Api.Error(result.IsLockedOut ? 429 : 401, result.IsLockedOut ? "尝试次数过多，请 5 分钟后重试。" : "用户名或密码不正确。");
        }).Csrf().RequireRateLimiting("account");
        group.MapPost("/logout", async (SignInManager<IdentityUser> signIn) => { await signIn.SignOutAsync(); return Results.NoContent(); }).RequireAuthorization().Csrf();
        group.MapPost("/change-password", async (PasswordChange input, HttpContext http, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn) =>
        {
            if (input.CurrentPassword is null || input.NewPassword is null || input.NewPassword.Length > 128) return Api.Error(400, "密码长度无效。");
            var user = (await users.GetUserAsync(http.User))!;
            var result = await users.ChangePasswordAsync(user, input.CurrentPassword, input.NewPassword);
            if (!result.Succeeded) return Api.Error(400, IdentityError(result));
            await signIn.RefreshSignInAsync(user); return Results.NoContent();
        }).RequireAuthorization().Csrf();
    }
    private static string IdentityError(IdentityResult result) => result.Errors.Any(x => x.Code.StartsWith("Duplicate", StringComparison.Ordinal)) ? "该用户名已被注册。" : result.Errors.Any(x => x.Code == "PasswordMismatch") ? "当前密码不正确。" : "密码至少 8 位，须包含字母和数字。";
    [GeneratedRegex("^[A-Za-z0-9_]{3,32}$")]
    private static partial Regex UsernamePattern();
}
