using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Alerts;
using DispatchOS.Application.Features.Fleet;
using DispatchOS.Application.Persistence;
using DispatchOS.Domain.Alerts;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using DispatchOS.Domain.Simulation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DispatchOS.Application.Background;

/// <summary>Base for singleton periodic jobs: runs only while holding a named lease.</summary>
public abstract class LeasedPeriodicJob(LeaseService leases, TimeProvider clock, ILogger logger) : BackgroundService
{
    protected TimeProvider Clock { get; } = clock;

    protected abstract string LeaseName { get; }
    protected abstract TimeSpan Interval { get; }

    protected abstract Task RunOnceAsync(CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Stagger start-up so replicas do not stampede.
        try { await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(250, 1500)), Clock, stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await leases.TryAcquireAsync(LeaseName, Interval * 3, stoppingToken))
                    await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                DispatchMetrics.WorkerFailures.Add(1, new KeyValuePair<string, object?>("worker", LeaseName));
                logger.LogError(ex, "{Job} failed", LeaseName);
            }
            try { await Task.Delay(Interval, Clock, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
        try { await leases.ReleaseAsync(LeaseName, CancellationToken.None); }
        catch (Exception ex) { logger.LogDebug(ex, "Lease release failed during shutdown"); }
    }
}

/// <summary>Flags active orders that have passed their deadline (raises DeliveryDelayed → alert).</summary>
public sealed class LateDeliveryMonitor(IServiceScopeFactory scopes, LeaseService leases, IOptions<WorkerOptions> options,
    TimeProvider clock, ILogger<LateDeliveryMonitor> logger) : LeasedPeriodicJob(leases, clock, logger)
{
    protected override string LeaseName => "monitor.late-deliveries";
    protected override TimeSpan Interval => options.Value.LateDeliveryInterval;

    protected override async Task RunOnceAsync(CancellationToken ct) => await DetectAsync(ct);

    public async Task<int> DetectAsync(CancellationToken ct)
    {
        var now = Clock.GetUtcNow();
        var open = new[] { OrderStatus.Pending, OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit };
        List<(Guid Org, Guid Id, DateTimeOffset? SimNow)> late;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
            // Real orders: judged against wall-clock time.
            late = (await db.Orders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => !o.IsDelayed && open.Contains(o.Status) && o.SimulatedDeliverBy == null && o.DeliverBy < now)
                .OrderBy(o => o.DeliverBy).Take(500)
                .Select(o => new { o.OrganisationId, o.Id }).ToListAsync(ct))
                .Select(x => (x.OrganisationId, x.Id, (DateTimeOffset?)null)).ToList();

            // Simulated orders: judged against their run's simulated clock, so pausing or changing speed
            // never makes them late.
            var runs = await db.SimulationRuns.IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.Status != SimulationStatus.Stopped).ToListAsync(ct);
            foreach (var run in runs)
            {
                var simNow = run.SimulatedTime;
                late.AddRange((await db.Orders.IgnoreQueryFilters().AsNoTracking()
                    .Where(o => o.SimulationRunId == run.Id && !o.IsDelayed && open.Contains(o.Status) && o.SimulatedDeliverBy < simNow)
                    .OrderBy(o => o.SimulatedDeliverBy).Take(500)
                    .Select(o => new { o.OrganisationId, o.Id }).ToListAsync(ct))
                    .Select(x => (x.OrganisationId, x.Id, (DateTimeOffset?)simNow)));
            }
        }

        var flagged = 0;
        foreach (var group in late.GroupBy(x => x.Org))
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
            scope.ServiceProvider.GetRequiredService<RequestContext>().SetSystem(group.Key, "system:late-delivery-monitor");
            var simNowById = group.ToDictionary(x => x.Id, x => x.SimNow);
            var ids = simNowById.Keys.ToList();
            var orders = await db.Orders.Where(o => ids.Contains(o.Id)).ToListAsync(ct);
            flagged += orders.Count(o => o.MarkDelayed(now, simNowById[o.Id]));
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // An order changed concurrently; it will be re-evaluated on the next pass.
                logger.LogDebug("Late-delivery flagging raced with an update; retrying next cycle");
            }
        }
        if (flagged > 0) logger.LogInformation("Flagged {Count} late deliveries", flagged);
        return flagged;
    }
}

/// <summary>Raises an alert for on-duty drivers whose location has not updated recently.</summary>
public sealed class StaleLocationMonitor(IServiceScopeFactory scopes, LeaseService leases, IOptions<WorkerOptions> options,
    TimeProvider clock, ILogger<StaleLocationMonitor> logger) : LeasedPeriodicJob(leases, clock, logger)
{
    protected override string LeaseName => "monitor.stale-locations";
    protected override TimeSpan Interval => options.Value.StaleLocationInterval;

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        var now = Clock.GetUtcNow();
        var cutoff = now - DriverService.StaleLocationThreshold;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
        var onDuty = new[] { DriverAvailability.Available, DriverAvailability.Assigned, DriverAvailability.OnDelivery };
        var orgsWithLiveSim = await db.SimulationRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Status == SimulationStatus.Running).Select(r => r.OrganisationId).ToListAsync(ct);
        // Simulated drivers only report while a simulation is running; a paused simulation is not an incident.
        var stale = await db.Drivers.IgnoreQueryFilters().AsNoTracking()
            .Where(d => onDuty.Contains(d.AvailabilityStatus) && (d.LastLocationUpdate == null || d.LastLocationUpdate < cutoff))
            .Where(d => !d.IsSimulated || orgsWithLiveSim.Contains(d.OrganisationId))
            .OrderBy(d => d.LastLocationUpdate).Take(200).ToListAsync(ct);

        foreach (var group in stale.GroupBy(d => d.OrganisationId))
        {
            await using var orgScope = scopes.CreateAsyncScope();
            orgScope.ServiceProvider.GetRequiredService<RequestContext>().SetSystem(group.Key, "system:stale-location-monitor");
            var orgDb = orgScope.ServiceProvider.GetRequiredService<DispatchDbContext>();
            var alerts = orgScope.ServiceProvider.GetRequiredService<AlertService>();
            foreach (var d in group)
            {
                var age = d.LastLocationUpdate is { } t ? $"{(now - t).TotalMinutes:F0} min ago" : "never";
                await alerts.RaiseIfNewAsync(OperationalAlert.Raise(group.Key, AlertType.DriverLocationStale, AlertSeverity.Warning,
                    $"No location from {d.CallSign}", $"{d.CallSign} is on duty but last reported a location {age}.",
                    $"driver-stale:{d.Id}", now, null, d.Id, d.IsSimulated), ct);
            }
            try { await orgDb.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex)) { /* raced with another raiser */ }
        }
    }
}

/// <summary>Prunes bounded-retention tables.</summary>
public sealed class MaintenanceJob(IServiceScopeFactory scopes, LeaseService leases, IOptions<WorkerOptions> options,
    TimeProvider clock, ILogger<MaintenanceJob> logger) : LeasedPeriodicJob(leases, clock, logger)
{
    protected override string LeaseName => "maintenance.retention";
    protected override TimeSpan Interval => options.Value.MaintenanceInterval;

    protected override async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
        var now = Clock.GetUtcNow();
        var stream = await db.Database.ExecuteSqlAsync($"DELETE FROM stream_events WHERE occurred_at < {now.AddHours(-24)}", ct);
        var idem = await db.Database.ExecuteSqlAsync($"DELETE FROM idempotency_records WHERE created_at < {now.AddHours(-24)}", ct);
        var tracking = await db.Database.ExecuteSqlAsync($"DELETE FROM tracking_events WHERE timestamp < {now.AddHours(-48)}", ct);
        var outbox = await db.Database.ExecuteSqlAsync($"DELETE FROM outbox_messages WHERE processed_at < {now.AddDays(-7)}", ct);
        logger.LogInformation("Retention: removed {Stream} stream events, {Idem} idempotency records, {Tracking} tracking points, {Outbox} outbox messages",
            stream, idem, tracking, outbox);
    }
}
