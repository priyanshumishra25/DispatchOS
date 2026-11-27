using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Simulation;
using DispatchOS.Application.Persistence;
using DispatchOS.Domain.Simulation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DispatchOS.Application.Background;

/// <summary>
/// Advances running simulations. A run is owned by exactly one worker at a time through a lease on
/// its row (claimed with a conditional UPDATE, renewed on every committed tick, expiring after 15 s
/// so another replica can take over a crashed owner's run).
/// </summary>
public sealed class SimulationRunner(
    IServiceScopeFactory scopes,
    SimulationTickProcessor processor,
    WorkerIdentity identity,
    TimeProvider clock,
    ILogger<SimulationRunner> logger) : BackgroundService
{
    private readonly Dictionary<Guid, DateTimeOffset> _nextDue = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Simulation runner started as {Worker}", identity.Id);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var owned = await ClaimAsync(stoppingToken);
                foreach (var (runId, interval) in owned)
                {
                    var now = clock.GetUtcNow();
                    if (_nextDue.TryGetValue(runId, out var due) && due > now) continue;
                    _nextDue[runId] = now + interval;
                    var outcome = await processor.ExecuteTickAsync(runId, identity.Id, stoppingToken);
                    if (outcome.Advanced && outcome.Tick % 50 == 0)
                        logger.LogInformation("Run {Run} tick {Tick}: {Actions} actions, {Failures} not applied, {Ms:F0} ms",
                            runId, outcome.Tick, outcome.Actions, outcome.Failures, outcome.DurationMs);
                }
                foreach (var stale in _nextDue.Keys.Except(owned.Select(o => o.RunId)).ToList()) _nextDue.Remove(stale);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                DispatchMetrics.WorkerFailures.Add(1, new KeyValuePair<string, object?>("worker", "simulation"));
                logger.LogError(ex, "Simulation runner iteration failed");
                try { await Task.Delay(TimeSpan.FromSeconds(1), clock, stoppingToken); } catch (OperationCanceledException) { break; }
            }

            try { await Task.Delay(TimeSpan.FromMilliseconds(50), clock, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
        await ReleaseAllAsync();
        logger.LogInformation("Simulation runner stopped");
    }

    private async Task<List<(Guid RunId, TimeSpan Interval)>> ClaimAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
        var ids = await db.Database.SqlQuery<Guid>($"""
            UPDATE simulation_runs
            SET lease_owner = {identity.Id},
                lease_expires_at = CASE WHEN lease_owner = {identity.Id} THEN lease_expires_at ELSE now() + interval '15 seconds' END
            WHERE status = 'Running'
              AND (lease_owner IS NULL OR lease_owner = {identity.Id} OR lease_expires_at < now())
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        if (ids.Count == 0) return [];
        var speeds = await db.SimulationRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.Speed }).ToListAsync(ct);
        return speeds.Select(s => (s.Id, TimeSpan.FromMilliseconds(SimulationRun.BaseTickIntervalMs / s.Speed))).ToList();
    }

    /// <summary>Graceful shutdown: hand runs back immediately instead of waiting for lease expiry.</summary>
    private async Task ReleaseAllAsync()
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
            await db.Database.ExecuteSqlAsync(
                $"UPDATE simulation_runs SET lease_owner = NULL, lease_expires_at = NULL WHERE lease_owner = {identity.Id}");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not release simulation leases on shutdown");
        }
    }
}
