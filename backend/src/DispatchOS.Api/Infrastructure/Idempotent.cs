using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Idempotency;

namespace DispatchOS.Api.Infrastructure;

/// <summary>Executes a mutation honouring an optional <c>Idempotency-Key</c> header.</summary>
public static class Idempotent
{
    public const string Header = "Idempotency-Key";
    public const string ReplayedHeader = "Idempotent-Replayed";

    public static async Task<IResult> RunAsync<TBody>(HttpContext http, TBody body, int successStatus,
        Func<CancellationToken, Task<object>> work)
    {
        var ct = http.RequestAborted;
        var key = http.Request.Headers[Header].ToString();
        if (string.IsNullOrEmpty(key))
        {
            var result = await work(ct);
            return Results.Json(result, DispatchJson.Options, statusCode: successStatus);
        }

        var service = http.RequestServices.GetRequiredService<IdempotencyService>();
        var hash = IdempotencyService.Hash(http.Request.Method, http.Request.Path, DispatchJson.Serialize(body));
        var outcome = await service.ExecuteAsync(key, hash, successStatus, work, ct);
        if (outcome.Replayed) http.Response.Headers[ReplayedHeader] = "true";
        return Results.Content(outcome.Body, "application/json", System.Text.Encoding.UTF8, outcome.StatusCode);
    }
}
