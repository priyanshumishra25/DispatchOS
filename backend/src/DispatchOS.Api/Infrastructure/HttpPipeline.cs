using System.Diagnostics;
using System.Security.Claims;
using System.Text.RegularExpressions;
using DispatchOS.Application.Common;
using DispatchOS.Application.Identity;
using Microsoft.AspNetCore.Antiforgery;

namespace DispatchOS.Api.Infrastructure;

/// <summary>Accepts a safe inbound X-Correlation-Id or creates one, and echoes it on the response.</summary>
public sealed partial class CorrelationMiddleware(RequestDelegate next, ILogger<CorrelationMiddleware> logger)
{
    public const string Header = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext http, RequestContext context)
    {
        var inbound = http.Request.Headers[Header].ToString();
        var id = !string.IsNullOrEmpty(inbound) && SafeId().IsMatch(inbound)
            ? inbound
            : Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
        context.CorrelationId = id;
        Activity.Current?.SetTag("correlation.id", id);
        http.Response.Headers[Header] = id;
        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
            await next(http);
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex SafeId();
}

/// <summary>Projects the authenticated principal into the scoped <see cref="RequestContext"/>.</summary>
public sealed class RequestContextMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, RequestContext context)
    {
        var user = http.User;
        if (user.Identity?.IsAuthenticated == true &&
            Guid.TryParse(user.FindFirstValue(DispatchClaims.OrganisationId), out var org) &&
            Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            var actor = $"user:{user.FindFirstValue(ClaimTypes.Email) ?? userId.ToString()}";
            context.SetUser(org, userId, actor, user.FindAll(ClaimTypes.Role).Select(c => c.Value));
            Activity.Current?.SetTag("enduser.id", userId);
            Activity.Current?.SetTag("dispatchos.org", org);
        }
        await next(http);
    }
}

/// <summary>
/// Double-submit CSRF protection for cookie-authenticated API calls: every unsafe request must
/// carry the X-XSRF-TOKEN header matching the antiforgery cookie pair.
/// </summary>
public sealed class CsrfMiddleware(RequestDelegate next, IAntiforgery antiforgery)
{
    public const string HeaderName = "X-XSRF-TOKEN";
    public const string CookieName = "XSRF-TOKEN";

    public async Task InvokeAsync(HttpContext http)
    {
        if (http.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(http.Request.Method) &&
            !HttpMethods.IsHead(http.Request.Method) && !HttpMethods.IsOptions(http.Request.Method))
        {
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                http.Response.StatusCode = StatusCodes.Status400BadRequest;
                await Results.Problem(
                    title: "CSRF token missing or invalid",
                    detail: $"Fetch GET /api/v1/auth/csrf and send the token in the {HeaderName} header.",
                    statusCode: StatusCodes.Status400BadRequest,
                    extensions: new Dictionary<string, object?> { ["code"] = "security.csrf" }).ExecuteAsync(http);
                return;
            }
        }
        await next(http);
    }

    /// <summary>Issues a fresh request token bound to the current principal and exposes it to the SPA.</summary>
    public static string Issue(HttpContext http, IAntiforgery antiforgery, bool secure)
    {
        var tokens = antiforgery.GetAndStoreTokens(http);
        http.Response.Cookies.Append(CookieName, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false, // must be readable by the SPA to echo in the header
            SameSite = SameSiteMode.Strict,
            Secure = secure,
            Path = "/",
        });
        return tokens.RequestToken!;
    }
}
