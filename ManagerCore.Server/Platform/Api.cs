using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;

namespace ManagerCore.Server.Platform;

public static class Api
{
    public static string OwnerId(this ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("未登录。");
    public static IResult Error(int status, string message) => Results.Problem(statusCode: status, title: "请求未完成", detail: message);
    public static RouteHandlerBuilder Csrf(this RouteHandlerBuilder route) => route.AddEndpointFilter(async (context, next) =>
    {
        try { await context.HttpContext.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context.HttpContext); }
        catch (AntiforgeryValidationException) { return Error(400, "页面验证已失效，请刷新页面后重试。"); }
        return await next(context);
    });
}
