using System.Net;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Features.Realtime;
using DispatchOS.Application.Features.Simulation;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Orders;
using DispatchOS.Domain.Simulation;
using DispatchOS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchOS.IntegrationTests;

[Collection(ApiCollection.Name)]
public class SimulationIntegrationTests(DispatchApiFactory factory)
{
    private const string Worker = "integration-test-worker";

    private async Task<SimulationStatusDto> StartAsync(ApiClient client, ScenarioKind scenario, int seed)
    {
        await client.PostAsync<object>("/api/v1/simulations/reset", null);
        var start = await client.PostAsync<SimulationStatusDto>("/api/v1/simulations/start", new StartSimulationRequest(scenario, seed, 10));
        Assert.Equal(HttpStatusCode.OK, start.Status);
        await factory.WithDbAsync(client.OrganisationId, db =>
            db.Database.ExecuteSqlAsync($"UPDATE simulation_runs SET lease_owner = {Worker}, lease_expires_at = now() + interval '1 hour' WHERE id = {start.Body!.RunId}"));
        return start.Body!;
    }

    private async Task TickAsync(Guid runId, int ticks)
    {
        var processor = factory.Services.GetRequiredService<SimulationTickProcessor>();
        for (var i = 0; i < ticks; i++) Assert.True((await processor.ExecuteTickAsync(runId, Worker, CancellationToken.None)).Advanced);
    }

    [Fact]
    public async Task Simulation_drives_real_state_transitions_without_breaking_invariants()
    {
        var client = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var run = await StartAsync(client, ScenarioKind.NormalOperations, 7);
        await TickAsync(run.RunId, 40);

        var status = (await client.GetAsync<SimulationStatusDto>("/api/v1/simulations/current")).Body!;
        Assert.Equal(40, status.Tick);
        await factory.WithDbAsync(client.OrganisationId, async db =>
        {
            var orders = await db.Orders.AsNoTracking().Where(o => o.SimulationRunId == run.RunId).ToListAsync();
            Assert.True(orders.Count >= ScenarioCatalog.Get(ScenarioKind.NormalOperations).InitialOrders);
            Assert.All(orders, o => Assert.True(o.IsSimulated));
            Assert.Contains(orders, o => o.Status != OrderStatus.Pending);
            Assert.True(await db.Assignments.CountAsync(a => a.AssignmentMethod == AssignmentMethod.Simulation) > 0);

            var holding = new[] { OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit };
            foreach (var d in await db.Drivers.AsNoTracking().Where(d => d.IsSimulated).ToListAsync())
            {
                Assert.Equal(await db.Orders.CountAsync(o => o.AssignedDriverId == d.Id && holding.Contains(o.Status)), d.ActiveAssignmentCount);
                Assert.True(d.ActiveAssignmentCount <= d.MaximumCapacity);
                Assert.InRange(d.LastKnownLatitude!.Value, SydneyGeography.MinLat, SydneyGeography.MaxLat);
                Assert.InRange(d.LastKnownLongitude!.Value, SydneyGeography.MinLng, SydneyGeography.MaxLng);
            }
            Assert.True(await db.AuditEvents.AnyAsync(a => a.ActorLabel == "simulation:NormalOperations"));
            Assert.True(await db.TrackingEvents.AnyAsync(t => t.Source == "simulation"));
            return true;
        });
    }

    [Fact]
    public async Task Contention_scenario_rejects_competing_assignments()
    {
        var client = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var run = await StartAsync(client, ScenarioKind.DispatchContention, 3);
        await TickAsync(run.RunId, 6);

        var status = (await client.GetAsync<SimulationStatusDto>("/api/v1/simulations/current")).Body!;
        Assert.True(status.Stats.GetProperty("contendedAttempts").GetInt32() > 0);
        Assert.True(status.Stats.GetProperty("conflicts").GetInt32() > 0);
        await factory.WithDbAsync(client.OrganisationId, async db =>
        {
            var duplicates = await db.Assignments.Where(a => a.Status == AssignmentStatus.Active)
                .GroupBy(a => a.OrderId).Where(g => g.Count() > 1).CountAsync();
            Assert.Equal(0, duplicates);
            return true;
        });
    }

    [Fact]
    public async Task Paused_runs_are_not_advanced_and_lease_fencing_blocks_other_workers()
    {
        var client = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var run = await StartAsync(client, ScenarioKind.NormalOperations, 11);
        await TickAsync(run.RunId, 2);
        var processor = factory.Services.GetRequiredService<SimulationTickProcessor>();

        // A worker that does not own the lease cannot advance the run.
        Assert.False((await processor.ExecuteTickAsync(run.RunId, "someone-else", CancellationToken.None)).Advanced);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync<object>("/api/v1/simulations/pause", null)).Status);
        Assert.False((await processor.ExecuteTickAsync(run.RunId, Worker, CancellationToken.None)).Advanced);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync<object>("/api/v1/simulations/pause", null)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync<object>("/api/v1/simulations/start",
            new StartSimulationRequest(ScenarioKind.NormalOperations, 1, 1))).Status);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync<object>("/api/v1/simulations/stop", null)).Status);
    }

    [Fact]
    public async Task Strategy_comparison_is_deterministic()
    {
        var client = await ApiClient.LoginAsync(factory, Users.Viewer);
        var req = new StrategyComparisonRequest(ScenarioKind.PeakHourSurge, 5, 120);
        var a = (await client.PostAsync<StrategyComparisonDto>("/api/v1/dispatch/strategies/compare", req)).Body!;
        var b = (await client.PostAsync<StrategyComparisonDto>("/api/v1/dispatch/strategies/compare", req)).Body!;
        Assert.Equal(3, a.Results.Count);
        Assert.Equal(a.Results.Select(r => r.TraceHash), b.Results.Select(r => r.TraceHash));
        Assert.All(a.Results, r => Assert.Equal(a.Results[0].Created, r.Created)); // identical demand per strategy
    }

    [Fact]
    public async Task Reset_removes_only_simulated_data()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var client = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var realOrder = await Fleet.OrderAsync(client);
        var realDriver = await Fleet.OnDutyDriverAsync(admin);
        await StartAsync(client, ScenarioKind.NormalOperations, 1);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync<object>("/api/v1/simulations/reset", null)).Status);
        await factory.WithDbAsync(client.OrganisationId, async db =>
        {
            Assert.False(await db.Orders.AnyAsync(o => o.IsSimulated));
            Assert.False(await db.Drivers.AnyAsync(d => d.IsSimulated));
            Assert.True(await db.Orders.AnyAsync(o => o.Id == realOrder.Id));
            Assert.True(await db.Drivers.AnyAsync(d => d.Id == realDriver.Id));
            return true;
        });
    }

    [Fact]
    public async Task Replacing_the_simulated_fleet_releases_real_orders_it_held()
    {
        var client = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var run = await StartAsync(client, ScenarioKind.NormalOperations, 21);
        await TickAsync(run.RunId, 1); // bootstrap: drivers on duty
        var simDriver = await factory.WithDbAsync(client.OrganisationId, db => db.Drivers.AsNoTracking()
            .Where(d => d.IsSimulated && d.AvailabilityStatus == Domain.Fleet.DriverAvailability.Available).OrderBy(d => d.CallSign).FirstAsync());
        var real = await Fleet.OrderAsync(client);
        await Fleet.AssignAsync(client, real, Application.Realtime.DriverSummaryDto.From(simDriver));
        await client.PostAsync<object>("/api/v1/simulations/stop", null);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync<object>("/api/v1/simulations/reset", null)).Status);
        var detail = (await client.GetAsync<Application.Features.Orders.OrderDetailDto>($"/api/v1/orders/{real.Id}")).Body!;
        Assert.Equal(OrderStatus.Pending, detail.Order.Status);
        Assert.Contains(detail.Timeline, t => t.Action == "order.pending" && t.Data!.Contains("Simulated fleet replaced"));
    }
}
