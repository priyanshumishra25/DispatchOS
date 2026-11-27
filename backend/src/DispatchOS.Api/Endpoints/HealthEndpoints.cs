using System.Diagnostics;
using DispatchOS.Api.Realtime;
using DispatchOS.Application.Identity;
using DispatchOS.Application.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Api.Endpoints;

public sealed record LeaseDto(string Name, string Owner, DateTimeOffset ExpiresAt);
public sealed record DiagnosticsDto(
    string Status, DateTimeOffset ServerTime, string Version, double DatabaseLatencyMs,
    int OutboxPending, int OutboxParkedFailures, double? OldestPendingOutboxSeconds,
    long StreamHead, bool RelayListening, DateTimeOffset? RelayLastNotification, long RelayEventsPublished,
    int SignalRConnections, IReadOnlyList<LeaseDto> Leases, bool WorkersInProcess);

public static class HealthEndpoints
{
    public static void MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        // Liveness: the process is up and serving requests. No dependency checks (avoids restart storms).
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        // Readiness: dependencies required to serve traffic are reachable.
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

        app.MapGet("/api/v1/health", async (DispatchDbContext db, RealtimeRelay relay, ConnectionRegistry registry,
                RequestContextAccessor _, IConfiguration config, CancellationToken ct) =>
            {
                var sw = Stopwatch.StartNew();
                await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
                var latency = sw.Elapsed.TotalMilliseconds;
                var org = db.Context.RequiredOrganisationId;
                var pending = await db.OutboxMessages.CountAsync(m => m.ProcessedAt == null && m.FailedAt == null, ct);
                var parked = await db.OutboxMessages.CountAsync(m => m.FailedAt != null, ct);
                var oldest = await db.OutboxMessages.Where(m => m.ProcessedAt == null && m.FailedAt == null)
                    .OrderBy(m => m.CreatedAt).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(ct);
                var head = await db.EventStreams.Where(s => s.OrganisationId == org).Select(s => (long?)s.LastSequence).SingleOrDefaultAsync(ct) ?? 0;
                var leases = await db.JobLeases.AsNoTracking().OrderBy(l => l.Name)
                    .Select(l => new LeaseDto(l.Name, l.Owner, l.ExpiresAt)).ToListAsync(ct);
                var now = DateTimeOffset.UtcNow;
                var status = parked > 0 ? "Degraded" : relay.Listening ? "Healthy" : "Degraded";
                return TypedResults.Ok(new DiagnosticsDto(status, now,
                    typeof(HealthEndpoints).Assembly.GetName().Version?.ToString() ?? "dev", Math.Round(latency, 2),
                    pending, parked, oldest is null ? null : Math.Round((now - oldest.Value).TotalSeconds, 1),
                    head, relay.Listening, relay.LastNotificationAt, relay.EventsPublished, registry.Total, leases,
                    config.GetValue("Workers:Enabled", true)));
            })
            .WithTags("Health")
            .RequireAuthorization(Policies.CanView)
            .WithSummary("Operational diagnostics: database latency, outbox backlog, realtime relay and worker leases.");
    }
}

/// <summary>Placeholder dependency to keep the diagnostics endpoint signature explicit about request scope.</summary>
public sealed class RequestContextAccessor;
