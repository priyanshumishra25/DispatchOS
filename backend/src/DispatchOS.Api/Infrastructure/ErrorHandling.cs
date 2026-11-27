using DispatchOS.Application.Common;
using DispatchOS.Domain.Common;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace DispatchOS.Api.Infrastructure;

/// <summary>Maps exceptions to RFC 9457 ProblemDetails with a stable machine-readable <c>code</c>.</summary>
public sealed class ProblemExceptionHandler(IProblemDetailsService problems, ILogger<ProblemExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is OperationCanceledException && http.RequestAborted.IsCancellationRequested)
        {
            http.Response.StatusCode = 499; // client closed request
            return true;
        }

        var (status, code, title, detail) = exception switch
        {
            DomainException d => (StatusFor(d.Kind), d.Code, TitleFor(d.Kind), d.Message),
            ValidationException v => (400, "validation.failed", "Validation failed", v.Message),
            BadHttpRequestException b => (b.StatusCode, "request.invalid", "Bad request", b.Message),
            _ when DatabaseErrors.Translate(exception) is { } t => (StatusFor(t.Kind), t.Code, TitleFor(t.Kind), t.Message),
            _ => (500, "server.error", "An unexpected error occurred", "The error has been logged. Quote the correlation id when reporting it."),
        };

        if (status >= 500) logger.LogError(exception, "Unhandled exception");
        else if (status == 409) logger.LogInformation("Conflict {Code}: {Detail}", code, detail);
        else logger.LogDebug("Request failed {Status} {Code}: {Detail}", status, code, detail);

        http.Response.StatusCode = status;
        var pd = new ProblemDetails
        {
            Status = status, Title = title, Detail = detail, Type = $"https://dispatchos.dev/errors/{code}",
            Instance = http.Request.Path,
        };
        pd.Extensions["code"] = code;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = pd, Exception = exception });
    }

    private static int StatusFor(DomainErrorKind kind) => kind switch
    {
        DomainErrorKind.NotFound => 404,
        DomainErrorKind.Conflict => 409,
        _ => 422,
    };

    private static string TitleFor(DomainErrorKind kind) => kind switch
    {
        DomainErrorKind.NotFound => "Not found",
        DomainErrorKind.Conflict => "Conflict",
        _ => "Business rule violated",
    };
}

/// <summary>Runs the FluentValidation validator for the endpoint's body argument of type <typeparamref name="T"/>.</summary>
public sealed class ValidationFilter<T> : IEndpointFilter where T : class
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var validator = ctx.HttpContext.RequestServices.GetService<IValidator<T>>();
        var arg = ctx.Arguments.OfType<T>().FirstOrDefault();
        if (validator is null) return await next(ctx);
        if (arg is null)
            return Results.Problem(title: "Request body is required", statusCode: 400,
                extensions: new Dictionary<string, object?> { ["code"] = "validation.body_required" });
        var result = await validator.ValidateAsync(arg, ctx.HttpContext.RequestAborted);
        if (result.IsValid) return await next(ctx);
        return Results.ValidationProblem(
            result.ToDictionary(),
            title: "Validation failed",
            extensions: new Dictionary<string, object?> { ["code"] = "validation.failed" });
    }
}

public static class ValidationExtensions
{
    public static RouteHandlerBuilder Validate<T>(this RouteHandlerBuilder b) where T : class =>
        b.AddEndpointFilter<ValidationFilter<T>>().ProducesValidationProblem();
}
