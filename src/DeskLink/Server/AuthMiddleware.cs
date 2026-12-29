using System.Net;
using DeskLink.Security;
using Microsoft.AspNetCore.Http;

namespace DeskLink.Server;

public static class AuthMiddleware
{
    public const string SessionCookieName = "dl_session";
    public const string ClientHeaderName = "X-DeskLink-Client";

    private static readonly HashSet<string> PublicPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/",
        "/index.html",
        "/style.css",
        "/app.js",
        "/manifest.json",
        "/sw.js",
        "/icon.svg",
        "/pair",
        "/api/health",
        "/api/auth/status",
        "/api/auth/login",
        "/api/auth/resume"
    };

    public static string GetClientIp(HttpContext context)
    {
        var remote = context.Connection.RemoteIpAddress;
        bool isLoopback = remote is null || IPAddress.IsLoopback(remote);
        if (isLoopback)
        {
            string? cfIp = context.Request.Headers["CF-Connecting-IP"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(cfIp))
                return cfIp.Trim();

            string? xff = context.Request.Headers["X-Forwarded-For"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(xff))
            {
                string first = xff.Split(',', 2, StringSplitOptions.TrimEntries)[0];
                if (!string.IsNullOrWhiteSpace(first))
                    return first;
            }
        }

        return remote?.ToString() ?? "unknown";
    }

    public static string? GetSessionCookie(HttpContext context) =>
        context.Request.Cookies.TryGetValue(SessionCookieName, out string? value) ? value : null;

    public static void SetSessionCookie(HttpContext context, string sessionToken)
    {
        context.Response.Cookies.Append(SessionCookieName, sessionToken, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = TimeSpan.FromDays(365),
            IsEssential = true
        });
    }

    public static void ClearSessionCookie(HttpContext context)
    {
        context.Response.Cookies.Delete(SessionCookieName, new CookieOptions { Path = "/" });
    }

    public static async Task InvokeAsync(HttpContext context, RequestDelegate next, AuthService authService)
    {
        string path = context.Request.Path.Value ?? "/";

        if (PublicPaths.Contains(path))
        {
            await next(context);
            return;
        }

        bool isProtected = path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/ws/", StringComparison.OrdinalIgnoreCase);

        if (!isProtected)
        {
            await next(context);
            return;
        }

        if (authService.IsPaused)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "paused",
                message = "Доступ на ПК временно поставлен на паузу"
            });
            return;
        }

        string? sessionToken = GetSessionCookie(context);
        var session = authService.ValidateSession(sessionToken);
        if (session is null || string.IsNullOrWhiteSpace(sessionToken))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "unauthorized" });
            return;
        }

        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            && (HttpMethods.IsPost(context.Request.Method)
                || HttpMethods.IsPut(context.Request.Method)
                || HttpMethods.IsDelete(context.Request.Method)))
        {
            string? header = context.Request.Headers[ClientHeaderName].FirstOrDefault();
            if (!string.Equals(header, "1", StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "missing_client_header",
                    message = "Требуется заголовок X-DeskLink-Client: 1"
                });
                return;
            }
        }

        context.Items["dl_session_id"] = session.Id;
        context.Items["dl_session_token"] = sessionToken;
        await next(context);
    }
}
