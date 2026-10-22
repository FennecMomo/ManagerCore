using System.Security.Claims;

namespace ManagerCore.Server.Platform;

public static class Api
{
    public static string OwnerId(this ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("未登录。");
    public static IResult Error(int status, string message) => Results.Problem(statusCode: status, title: "请求未完成", detail: message);
}
