using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Realtime;
using DispatchOS.Application.Persistence;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using DispatchOS.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Features.Simulation;

/// <summary>
/// Controls simulation runs. Starting a run replaces the organisation's previous simulated
/// dataset (fleet, orders, alerts, tracking). Non-simulated data is never modified.
/// </summary>
public sealed class SimulationService(DispatchDbContext db, RequestContext context, TransactionRunner tx, TimeProvider clock,
    Dispatch.OrderWorkflow workflow)
{
    public static IReadOnlyList<ScenarioDto> Scenarios() => ScenarioCatalog.All
        .Select(s => new ScenarioDto(s.Kind, s.Name, s.Description, s.Demonstrates, s.DriverCount, s.InitialOrders, s.OnDutyFraction))
        .ToList();

    public async Task<SimulationStatusDto?> StatusAsync(CancellationToken ct)
    {
        var run = await db.SimulationRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(ct);
        return run is null ? null : SimulationStatusDto.From(run);
    }

    public async Task<SimulationStatusDto> StartAsync(StartSimulationRequest r, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            if (await db.SimulationRuns.AnyAsync(x => x.Status != SimulationStatus.Stopped, c))
                throw DomainException.Conflict("simulation.already_running", "Stop the current simulation before starting another.");

            await DeleteSimulatedDataAsync(c);

            var now = clock.GetUtcNow();
            var scenario = ScenarioCatalog.Get(r.Scenario);
            var seed = r.Seed ?? 42;
            var run = SimulationRun.Start(context.RequiredOrganisationId, r.Scenario, seed, r.Speed, now, context.UserId);
            db.SimulationRuns.Add(run);

            foreach (var m in SimulationEngine.GenerateFleet(scenario, seed, run.Id))
            {
                var vehicle = Vehicle.Create(run.OrganisationId, m.Registration, m.VehicleType, m.VehicleCapacityKg, now, isSimulated: true, id: m.VehicleId);
                var driver = Driver.Create(run.OrganisationId, m.Name, m.CallSign, m.Capacity, now, isSimulated: true, id: m.DriverId);
                driver.AssignVehicle(vehicle);
                driver.UpdateLocation(m.Start, now);
                db.Vehicles.Add(vehicle);
                db.Drivers.Add(driver);
            }
            await db.SaveChangesAsync(c);
            return SimulationStatusDto.From(run);
        }, ct);

    public Task<SimulationStatusDto> PauseAsync(CancellationToken ct) => MutateAsync((run, now) => run.Pause(now), ct);

    public async Task<SimulationStatusDto> ResumeAsync(CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var run = await LiveRunAsync(c);
            var paused = run.Resume(clock.GetUtcNow());
            // Wall-clock deadlines of in-flight simulated orders are shifted by the pause length so that
            // wall-clock analytics are not distorted by pausing. (Late alerts use the simulated clock.)
            if (paused > TimeSpan.Zero)
            {
                var terminal = new[] { nameof(OrderStatus.Delivered), nameof(OrderStatus.Cancelled) };
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE orders SET deliver_by = deliver_by + {paused}, version = version + 1
                    WHERE simulation_run_id = {run.Id} AND status <> ALL({terminal})
                    """, c);
            }
            await db.SaveChangesAsync(c);
            return SimulationStatusDto.From(run);
        }, ct);

    public Task<SimulationStatusDto> StopAsync(CancellationToken ct) => MutateAsync((run, now) => run.Stop(now), ct);

    public Task<SimulationStatusDto> ChangeSpeedAsync(int speed, CancellationToken ct) =>
        MutateAsync((run, now) => run.ChangeSpeed(speed, now), ct);

    /// <summary>Stops any live run and removes all simulated data for the organisation.</summary>
    public async Task ResetAsync(CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var live = await db.SimulationRuns.Where(x => x.Status != SimulationStatus.Stopped).ToListAsync(c);
            live.ForEach(x => x.Stop(clock.GetUtcNow()));
            await db.SaveChangesAsync(c);
            await DeleteSimulatedDataAsync(c);
        }, ct);

    public static async Task<StrategyComparisonDto> CompareStrategiesAsync(ScenarioKind scenario, int seed, int ticks, CancellationToken ct)
    {
        var tasks = StrategyNames.All.Select(s => Task.Run(() => OfflineSimulation.Run(scenario, seed, ticks, s), ct));
        var results = await Task.WhenAll(tasks);
        return new StrategyComparisonDto(scenario, seed, ticks, results[0].SimulatedHours, results,
        [
            "Offline, in-memory run of the same deterministic engine used by live simulations. No database writes.",
            "Every strategy sees identical demand (same seed); differences come only from dispatch decisions.",
            "Distances are straight-line; travel uses the documented speed and detour assumptions.",
            "Results describe this synthetic scenario only and are not a claim about real-world performance.",
        ]);
    }

    private async Task<SimulationStatusDto> MutateAsync(Action<SimulationRun, DateTimeOffset> change, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var run = await LiveRunAsync(c);
            change(run, clock.GetUtcNow());
            await db.SaveChangesAsync(c);
            return SimulationStatusDto.From(run);
        }, ct);

    private async Task<SimulationRun> LiveRunAsync(CancellationToken ct) =>
        await db.SimulationRuns.Where(x => x.Status != SimulationStatus.Stopped).SingleOrDefaultAsync(ct)
        ?? throw new DomainException("simulation.none_active", "No simulation is active.", DomainErrorKind.NotFound);

    private async Task DeleteSimulatedDataAsync(CancellationToken ct)
    {
        var org = context.RequiredOrganisationId;
        // Real orders held by simulated drivers go back to the queue through the normal workflow (audited,
        // streamed). Parcels already picked up by a simulated driver are recorded as failed so they can be re-queued.
        var simDrivers = await db.Drivers.Where(d => d.IsSimulated).Select(d => d.Id).ToListAsync(ct);
        var holdingStatuses = new[] { OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit };
        var held = await db.Orders.Where(o => !o.IsSimulated && o.AssignedDriverId != null && simDrivers.Contains(o.AssignedDriverId.Value)
                                              && holdingStatuses.Contains(o.Status)).OrderBy(o => o.Id).ToListAsync(ct);
        foreach (var order in held)
            await workflow.ApplyAsync(order, OrderStateMachine.IsReassignable(order.Status) ? Dispatch.OrderAction.Release : Dispatch.OrderAction.Fail,
                "Simulated fleet replaced", ct);
        if (held.Count > 0) await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        await db.Database.ExecuteSqlAsync($"DELETE FROM customer_notifications WHERE organisation_id = {org} AND order_id IN (SELECT id FROM orders WHERE organisation_id = {org} AND is_simulated)", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM orders WHERE organisation_id = {org} AND is_simulated", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM operational_alerts WHERE organisation_id = {org} AND is_simulated", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM tracking_events WHERE organisation_id = {org} AND driver_id IN (SELECT id FROM drivers WHERE organisation_id = {org} AND is_simulated)", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM drivers WHERE organisation_id = {org} AND is_simulated", ct);
        await db.Database.ExecuteSqlAsync($"DELETE FROM vehicles WHERE organisation_id = {org} AND is_simulated", ct);
    }
}
