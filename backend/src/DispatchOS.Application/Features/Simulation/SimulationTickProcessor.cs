using System.Diagnostics;
using System.Text.Json;
using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Features.Fleet;
using DispatchOS.Application.Features.Tracking;
using DispatchOS.Application.Persistence;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Geo;
using DispatchOS.Domain.Orders;
using DispatchOS.Domain.Simulation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DispatchOS.Application.Features.Simulation;

public sealed record TickOutcome(bool Advanced, long Tick, int Actions, int Failures, double DurationMs);

/// <summary>
/// Executes one simulation tick: loads the world from PostgreSQL (the source of truth), asks the
/// deterministic engine for a plan, and applies each action through the same application services
/// that serve API requests — so simulated activity obeys every invariant real activity does.
/// <para>
/// Delivery semantics: actions are applied at-least-once. If a worker crashes mid-tick, the next
/// lease holder re-plans the same tick; re-applied actions are harmless because order creation is
/// keyed by deterministic ids and lifecycle steps are rejected by the state machine when already
/// applied. The tick number is advanced with a compare-and-set fenced by lease ownership.
/// </para>
/// </summary>
public sealed class SimulationTickProcessor(IServiceScopeFactory scopes, ILogger<SimulationTickProcessor> logger)
{
    private static readonly OrderStatus[] Holding =
        [OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit];

    public async Task<TickOutcome> ExecuteTickAsync(Guid runId, string workerId, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<DispatchDbContext>();
        var clock = sp.GetRequiredService<TimeProvider>();

        var run = await db.SimulationRuns.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.Status != SimulationStatus.Running || run.LeaseOwner != workerId)
            return new TickOutcome(false, run?.Tick ?? 0, 0, 0, 0);

        var context = sp.GetRequiredService<RequestContext>();
        context.SetSystem(run.OrganisationId, $"simulation:{run.Scenario}");
        context.CorrelationId = $"sim-{run.Id:N}-{run.Tick}";
        using var activity = DispatchMetrics.Activity.StartActivity("simulation.tick");
        activity?.SetTag("simulation.run", run.Id);
        activity?.SetTag("simulation.tick", run.Tick);

        var scenario = ScenarioCatalog.Get(run.Scenario);
        var state = JsonSerializer.Deserialize<EngineState>(run.EngineState, DispatchJson.Options) ?? new EngineState();
        var world = await LoadWorldAsync(db, run, clock.GetUtcNow(), ct);
        var plan = SimulationEngine.Plan(scenario, run.Seed, run.Id, world, state);

        var failures = 0;
        foreach (var action in plan.Actions)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await ApplyAsync(sp, run, world, state, action, ct);
            }
            catch (Exception ex) when (ex is DomainException || DatabaseErrors.Translate(ex) is not null)
            {
                // Expected when a human intervened (e.g. cancelled an order the engine wanted to move).
                failures++;
                state.Stats.ApplyFailures++;
                logger.LogDebug("Simulation action {Action} not applied: {Message}", action.GetType().Name, ex.Message);
            }
            db.ChangeTracker.Clear();
        }

        var json = JsonSerializer.Serialize(state, DispatchJson.Options);
        var now = clock.GetUtcNow();
        var advanced = await db.Database.ExecuteSqlAsync($"""
            UPDATE simulation_runs
            SET tick = tick + 1, engine_state = {json}::jsonb, updated_at = {now},
                lease_expires_at = now() + interval '15 seconds'
            WHERE id = {run.Id} AND tick = {run.Tick} AND lease_owner = {workerId} AND status = 'Running'
            """, ct) == 1;

        sw.Stop();
        DispatchMetrics.SimulationTickDuration.Record(sw.Elapsed.TotalMilliseconds,
            new KeyValuePair<string, object?>("scenario", run.Scenario.ToString()));
        if (!advanced) logger.LogInformation("Tick {Tick} of run {Run} was not committed (lease lost or run paused)", run.Tick, run.Id);
        return new TickOutcome(advanced, run.Tick, plan.Actions.Count, failures, sw.Elapsed.TotalMilliseconds);
    }

    private static async Task<SimWorld> LoadWorldAsync(DispatchDbContext db, SimulationRun run, DateTimeOffset now, CancellationToken ct)
    {
        var simNow = run.SimulatedTime;
        var drivers = await (from d in db.Drivers.AsNoTracking()
                             join v in db.Vehicles.AsNoTracking() on d.AssignedVehicleId equals v.Id into vj
                             from v in vj.DefaultIfEmpty()
                             where d.IsSimulated
                             select new { d, v }).ToListAsync(ct);
        var driverIds = drivers.Select(x => x.d.Id).ToList();
        var orders = await db.Orders.AsNoTracking()
            .Where(o => (o.SimulationRunId == run.Id && o.Status != OrderStatus.Delivered && o.Status != OrderStatus.Cancelled &&
                         !(o.Status == OrderStatus.Failed && o.AttemptCount >= DeliveryOrder.MaxDeliveryAttempts)) ||
                        (o.AssignedDriverId != null && driverIds.Contains(o.AssignedDriverId.Value) && Holding.Contains(o.Status)))
            .OrderBy(o => o.AssignedAt).ThenBy(o => o.ReferenceNumber)
            .ToListAsync(ct);

        long seq = 0;
        return new SimWorld
        {
            Tick = run.Tick,
            SimTime = simNow,
            Drivers = drivers.Select(x => new SimDriver
            {
                Id = x.d.Id, CallSign = x.d.CallSign,
                Latitude = x.d.LastKnownLatitude ?? SydneyGeography.Zones[0].Centre.Latitude,
                Longitude = x.d.LastKnownLongitude ?? SydneyGeography.Zones[0].Centre.Longitude,
                Status = x.d.AvailabilityStatus, Capacity = x.d.MaximumCapacity, VehicleId = x.v?.Id,
                VehicleType = x.v?.VehicleType, VehicleCapacityKg = x.v?.CapacityKg,
                VehicleOperational = x.v?.OperationalStatus == VehicleStatus.Active,
            }).ToList(),
            Orders = orders.Select(o => new SimOrder
            {
                Id = o.Id, ReferenceNumber = o.ReferenceNumber, Status = o.Status, DriverId = o.AssignedDriverId,
                Pickup = o.Pickup.Point, Dropoff = o.Dropoff.Point, Priority = o.Priority, WeightKg = o.WeightKg,
                SimDeliverBy = o.SimulatedDeliverBy ?? simNow.AddMinutes(60),
                // Approximate simulated creation time from wall-clock age (used only for run statistics).
                SimCreatedAt = simNow - TimeSpan.FromTicks((long)(Math.Max(TimeSpan.FromSeconds(1).Ticks, (now - o.CreatedAt).Ticks) * run.TimeCompression)),
                AssignSeq = o.AssignedAt is null ? 0 : ++seq,
                Attempts = o.AttemptCount,
                Managed = o.SimulationRunId == run.Id,
            }).ToList(),
        };
    }

    private async Task ApplyAsync(IServiceProvider sp, SimulationRun run, SimWorld world, EngineState state, SimAction action, CancellationToken ct)
    {
        var db = sp.GetRequiredService<DispatchDbContext>();
        var clock = sp.GetRequiredService<TimeProvider>();
        switch (action)
        {
            case SetOnDutyAction a:
                await sp.GetRequiredService<DriverService>().SetDutyStatusAsync(a.DriverId, new SetDutyStatusRequest(DutyStatus.OnDuty, null, null), ct);
                break;

            case MoveDriversAction a:
            {
                var now = clock.GetUtcNow();
                var reports = a.Moves.Select(m => new LocationReport(m.DriverId, m.Latitude, m.Longitude, now)).ToList();
                // Persist sampled history (every 5th tick) to bound table growth; live positions update every tick.
                await sp.GetRequiredService<TrackingService>().ReportAsync(reports, TrackingSources.Simulation, run.Tick % 5 == 0, ct);
                break;
            }

            case CreateOrderAction a:
            {
                if (await db.Orders.AnyAsync(o => o.Id == a.OrderId, ct)) return; // re-applied after a crash
                var now = clock.GetUtcNow();
                var wallDeadline = now + run.ToWallClock(a.SimDeliverBy - world.SimTime);
                var order = DeliveryOrder.Create(run.OrganisationId, a.ReferenceNumber, a.CustomerName, a.Pickup, a.Dropoff,
                    a.Priority, a.WeightKg, wallDeadline, now, notes: "Simulated order", simulationRunId: run.Id, id: a.OrderId,
                    simulatedDeliverBy: a.SimDeliverBy, simulatedNow: world.SimTime);
                db.Orders.Add(order);
                await db.SaveChangesAsync(ct);
                break;
            }

            case AdvanceOrderAction a:
            {
                var workflow = sp.GetRequiredService<OrderWorkflow>();
                await sp.GetRequiredService<TransactionRunner>().ExecuteAsync(async c =>
                {
                    var order = await workflow.LoadOrderAsync(a.OrderId, c);
                    await workflow.ApplyAsync(order, Map(a.Step), a.Reason, c, world.SimTime);
                    await db.SaveChangesAsync(c);
                }, ct);
                break;
            }

            case AssignOrderAction a:
            {
                var version = await db.Orders.AsNoTracking().Where(o => o.Id == a.OrderId).Select(o => o.Version).SingleAsync(ct);
                await sp.GetRequiredService<AssignmentService>()
                    .ApplyScoredAsync(a.OrderId, version, a.Candidate, a.Decision, AssignmentMethod.Simulation, ct);
                break;
            }

            case ContendedAssignAction a:
                await ContendAsync(run, a, state, ct);
                break;

            case DriverUnavailableAction a:
            {
                await sp.GetRequiredService<DriverService>().SetDutyStatusAsync(a.DriverId,
                    new SetDutyStatusRequest(DutyStatus.Unavailable, a.Reason, null, a.FailLoaded), ct);
                if (a.Breakdown)
                {
                    db.ChangeTracker.Clear();
                    var vehicle = await (from d in db.Drivers.AsNoTracking()
                                         join v in db.Vehicles.AsNoTracking() on d.AssignedVehicleId equals v.Id
                                         where d.Id == a.DriverId
                                         select v).SingleOrDefaultAsync(ct);
                    if (vehicle is not null)
                        await sp.GetRequiredService<VehicleService>().SetStatusAsync(vehicle.Id,
                            new SetVehicleStatusRequest(VehicleStatus.Maintenance, vehicle.Version), ct);
                }
                break;
            }
        }
    }

    /// <summary>
    /// Fires one assignment attempt per rival driver at the same instant, each in its own scope and
    /// database connection, as independent dispatchers would. Exactly one may succeed.
    /// </summary>
    private async Task ContendAsync(SimulationRun run, ContendedAssignAction a, EngineState state, CancellationToken ct)
    {
        int version;
        await using (var s = scopes.CreateAsyncScope())
        {
            s.ServiceProvider.GetRequiredService<RequestContext>().SetSystem(run.OrganisationId, "simulation");
            version = await s.ServiceProvider.GetRequiredService<DispatchDbContext>().Orders.AsNoTracking()
                .Where(o => o.Id == a.OrderId).Select(o => o.Version).SingleAsync(ct);
        }

        using var gate = new SemaphoreSlim(0);
        var attempts = a.DriverIds.Select((driverId, i) => Task.Run(async () =>
        {
            await using var s = scopes.CreateAsyncScope();
            var ctx = s.ServiceProvider.GetRequiredService<RequestContext>();
            ctx.SetSystem(run.OrganisationId, $"simulation:virtual-dispatcher-{i + 1}");
            ctx.CorrelationId = $"sim-{run.Id:N}-{run.Tick}-contention";
            await gate.WaitAsync(ct);
            try
            {
                await s.ServiceProvider.GetRequiredService<AssignmentService>()
                    .AssignAsync(new AssignOrderRequest(a.OrderId, driverId, version), AssignmentMethod.Simulation, ct);
                return true;
            }
            catch (Exception ex) when (ex is DomainException || DatabaseErrors.Translate(ex) is not null)
            {
                return false;
            }
        }, ct)).ToList();
        gate.Release(attempts.Count);
        var results = await Task.WhenAll(attempts);
        var wins = results.Count(x => x);
        state.Stats.Conflicts += results.Length - wins;
        if (wins > 1)
            logger.LogCritical("INVARIANT VIOLATION: {Wins} concurrent assignments succeeded for order {Order}", wins, a.OrderId);
    }

    private static OrderAction Map(SimOrderStep step) => step switch
    {
        SimOrderStep.StartPickup => OrderAction.StartPickup,
        SimOrderStep.ConfirmPickup => OrderAction.ConfirmPickup,
        SimOrderStep.StartTransit => OrderAction.StartTransit,
        SimOrderStep.Deliver => OrderAction.Deliver,
        SimOrderStep.Fail => OrderAction.Fail,
        SimOrderStep.Requeue => OrderAction.Requeue,
        _ => throw new ArgumentOutOfRangeException(nameof(step)),
    };
}
