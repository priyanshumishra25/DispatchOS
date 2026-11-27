using System.Net;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Features.Orders;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using DispatchOS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DispatchOS.IntegrationTests;

/// <summary>
/// Contention scenarios against real PostgreSQL. Requests are released simultaneously from
/// independent clients (separate sessions, scopes and connections).
/// </summary>
[Collection(ApiCollection.Name)]
public class ConcurrencyTests(DispatchApiFactory factory)
{
    private static async Task<T[]> Simultaneously<T>(params Func<Task<T>>[] work)
    {
        using var gate = new SemaphoreSlim(0);
        var tasks = work.Select(w => Task.Run(async () => { await gate.WaitAsync(); return await w(); })).ToList();
        gate.Release(tasks.Count);
        return await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task Two_dispatchers_assigning_the_same_order_produce_exactly_one_assignment()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var a = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var b = await ApiClient.LoginAsync(factory, Users.Dispatcher2);
        var (d1, d2) = (await Fleet.OnDutyDriverAsync(admin), await Fleet.OnDutyDriverAsync(admin));
        var order = await Fleet.OrderAsync(a);

        var results = await Simultaneously(
            () => a.PostAsync<AssignmentResultDto>("/api/v1/assignments", new AssignOrderRequest(order.Id, d1.Id, order.Version)),
            () => b.PostAsync<AssignmentResultDto>("/api/v1/assignments", new AssignOrderRequest(order.Id, d2.Id, order.Version)));

        Assert.Single(results, r => r.Status == HttpStatusCode.Created);
        var loser = Assert.Single(results, r => r.Status == HttpStatusCode.Conflict);
        Assert.NotNull(loser.Code);
        await AssertInvariantsAsync(a.OrganisationId, [d1.Id, d2.Id], [order.Id]);
        await factory.WithDbAsync(a.OrganisationId, async db =>
        {
            Assert.Equal(1, await db.Drivers.Where(d => d.Id == d1.Id || d.Id == d2.Id).SumAsync(d => d.ActiveAssignmentCount));
            return true;
        });
    }

    [Fact]
    public async Task Two_orders_competing_for_a_capacity_one_driver_cannot_both_win()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var a = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var b = await ApiClient.LoginAsync(factory, Users.Dispatcher2);
        var driver = await Fleet.OnDutyDriverAsync(admin, capacity: 1);
        var (o1, o2) = (await Fleet.OrderAsync(a), await Fleet.OrderAsync(a));

        var results = await Simultaneously(
            () => a.PostAsync<AssignmentResultDto>("/api/v1/assignments", new AssignOrderRequest(o1.Id, driver.Id, o1.Version)),
            () => b.PostAsync<AssignmentResultDto>("/api/v1/assignments", new AssignOrderRequest(o2.Id, driver.Id, o2.Version)));

        Assert.Single(results, r => r.Status == HttpStatusCode.Created);
        Assert.Equal("driver.capacity_exceeded", Assert.Single(results, r => r.Status == HttpStatusCode.Conflict).Code);
        await AssertInvariantsAsync(a.OrganisationId, [driver.Id], [o1.Id, o2.Id]);
    }

    [Fact]
    public async Task Retried_request_with_same_idempotency_key_creates_one_assignment()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var driver = await Fleet.OnDutyDriverAsync(admin, capacity: 3);
        var order = await Fleet.OrderAsync(dispatcher);
        var request = new AssignOrderRequest(order.Id, driver.Id, order.Version);
        var key = $"retry-{Guid.NewGuid():N}";

        // A client timed out and retried several times, some retries overlapping the original.
        var concurrent = await Simultaneously(Enumerable.Range(0, 5)
            .Select(_ => (Func<Task<ApiResult<AssignmentResultDto>>>)(() => dispatcher.PostAsync<AssignmentResultDto>("/api/v1/assignments", request, key)))
            .ToArray());
        var later = await dispatcher.PostAsync<AssignmentResultDto>("/api/v1/assignments", request, key);

        var all = concurrent.Append(later).ToList();
        Assert.All(all, r => Assert.Equal(HttpStatusCode.Created, r.Status));
        Assert.Single(all.Select(r => r.Body!.AssignmentId).Distinct());
        Assert.Equal(5, all.Count(r => r.Raw.Headers.Contains("Idempotent-Replayed")));
        await factory.WithDbAsync(dispatcher.OrganisationId, async db =>
        {
            Assert.Equal(1, await db.Assignments.CountAsync(x => x.OrderId == order.Id));
            Assert.Equal(1, (await db.Drivers.SingleAsync(d => d.Id == driver.Id)).ActiveAssignmentCount);
            return true;
        });
    }

    [Fact]
    public async Task Reusing_an_idempotency_key_for_a_different_payload_is_rejected()
    {
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var key = $"k-{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.Created, (await dispatcher.PostAsync<OrderSummaryDto>("/api/v1/orders", Fleet.NewOrder(), key)).Status);
        var reused = await dispatcher.PostAsync<OrderSummaryDto>("/api/v1/orders", Fleet.NewOrder(OrderPriority.Urgent), key);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.Status);
        Assert.Equal("idempotency.key_reused", reused.Code);
    }

    [Fact]
    public async Task Driver_becoming_unavailable_during_dispatch_leaves_no_work_on_an_unavailable_driver()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var a = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var b = await ApiClient.LoginAsync(factory, Users.Dispatcher2);
        for (var round = 0; round < 5; round++)
        {
            var driver = await Fleet.OnDutyDriverAsync(admin, capacity: 2);
            var order = await Fleet.OrderAsync(a);
            await Simultaneously<object>(
                async () => await a.PostAsync<AssignmentResultDto>("/api/v1/assignments", new AssignOrderRequest(order.Id, driver.Id, order.Version)),
                async () => await b.PostAsync<DriverSummaryDto>($"/api/v1/drivers/{driver.Id}/duty-status", new { status = "Unavailable", reason = "Unwell" }));

            await AssertInvariantsAsync(a.OrganisationId, [driver.Id], [order.Id]);
            await factory.WithDbAsync(a.OrganisationId, async db =>
            {
                var d = await db.Drivers.AsNoTracking().SingleAsync(x => x.Id == driver.Id);
                if (d.AvailabilityStatus == DriverAvailability.Unavailable)
                {
                    Assert.Equal(0, d.ActiveAssignmentCount);
                    Assert.Equal(OrderStatus.Pending, (await db.Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id)).Status);
                }
                return true;
            });
        }
    }

    [Fact]
    public async Task Cancellation_racing_an_assignment_yields_one_consistent_outcome()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var a = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var b = await ApiClient.LoginAsync(factory, Users.Dispatcher2);
        var driver = await Fleet.OnDutyDriverAsync(admin, capacity: 10);
        for (var round = 0; round < 5; round++)
        {
            var order = await Fleet.OrderAsync(a);
            var results = await Simultaneously<HttpStatusCode>(
                async () => (await a.PostAsync<AssignmentResultDto>("/api/v1/assignments", new AssignOrderRequest(order.Id, driver.Id, order.Version))).Status,
                async () => (await b.PostAsync<OrderSummaryDto>($"/api/v1/orders/{order.Id}/transitions",
                    new OrderTransitionRequest(OrderAction.Cancel, "Customer cancelled", order.Version))).Status);

            // Both requests were based on version 1, so exactly one can win.
            Assert.Single(results, s => s is HttpStatusCode.Created or HttpStatusCode.OK);
            Assert.Single(results, s => s == HttpStatusCode.Conflict);
            await AssertInvariantsAsync(a.OrganisationId, [driver.Id], [order.Id]);
        }
    }

    [Fact]
    public async Task Stale_version_cannot_overwrite_a_newer_change()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var driver = await Fleet.OnDutyDriverAsync(admin);
        var order = await Fleet.OrderAsync(dispatcher);
        await Fleet.AssignAsync(dispatcher, order, driver);
        var stale = await Fleet.TransitionAsync(dispatcher, order.Id, OrderAction.Cancel, "Stale view", version: order.Version);
        Assert.Equal(HttpStatusCode.Conflict, stale.Status);
        Assert.Equal("order.version_mismatch", stale.Code);
        var current = (await dispatcher.GetAsync<OrderDetailDto>($"/api/v1/orders/{order.Id}")).Body!;
        Assert.Equal(OrderStatus.Assigned, current.Order.Status);

        var driverDetail = (await admin.GetAsync<DriverSummaryDto>($"/api/v1/drivers?search={driver.CallSign}")).Status;
        Assert.Equal(HttpStatusCode.OK, driverDetail);
        var staleProfile = await admin.PutAsync<DriverSummaryDto>($"/api/v1/drivers/{driver.Id}", new { name = "Renamed", maximumCapacity = 3, expectedVersion = 1 });
        Assert.Equal(HttpStatusCode.Conflict, staleProfile.Status);
        Assert.Equal("driver.version_mismatch", staleProfile.Code);
    }

    [Fact]
    public async Task Burst_of_concurrent_assignments_never_violates_capacity_or_order_ownership()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var clients = new[] { await ApiClient.LoginAsync(factory, Users.Dispatcher), await ApiClient.LoginAsync(factory, Users.Dispatcher2) };
        var drivers = new List<DriverSummaryDto>();
        for (var i = 0; i < 3; i++) drivers.Add(await Fleet.OnDutyDriverAsync(admin, capacity: 2));
        var orders = new List<OrderSummaryDto>();
        for (var i = 0; i < 10; i++) orders.Add(await Fleet.OrderAsync(clients[0]));

        // 40 requests: every order targeted at every driver, plus duplicates, all at once.
        var work = new List<Func<Task<HttpStatusCode>>>();
        var n = 0;
        foreach (var o in orders)
        foreach (var d in drivers)
        {
            var c = clients[n++ % 2];
            work.Add(async () => (await c.PostAsync<AssignmentResultDto>("/api/v1/assignments", new AssignOrderRequest(o.Id, d.Id, o.Version))).Status);
        }
        work.AddRange(orders.Take(10).Select(o => (Func<Task<HttpStatusCode>>)(async () =>
            (await clients[1].PostAsync<AssignmentResultDto>("/api/v1/assignments", new AssignOrderRequest(o.Id, drivers[0].Id, o.Version))).Status)));
        var statuses = await Simultaneously(work.ToArray());

        Assert.All(statuses, s => Assert.True(s is HttpStatusCode.Created or HttpStatusCode.Conflict, $"Unexpected {s}"));
        Assert.Equal(6, statuses.Count(s => s == HttpStatusCode.Created)); // 3 drivers × capacity 2
        await AssertInvariantsAsync(clients[0].OrganisationId, drivers.Select(d => d.Id).ToArray(), orders.Select(o => o.Id).ToArray());
    }

    [Fact]
    public async Task Database_constraints_are_the_last_line_of_defence()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var driver = await Fleet.OnDutyDriverAsync(admin, capacity: 1);
        var order = await Fleet.OrderAsync(dispatcher);
        await Fleet.AssignAsync(dispatcher, order, driver);

        await using var conn = new NpgsqlConnection(factory.ConnectionString);
        await conn.OpenAsync();
        await using (var over = new NpgsqlCommand("UPDATE drivers SET active_assignment_count = 2 WHERE id = @id", conn))
        {
            over.Parameters.AddWithValue("id", driver.Id);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => over.ExecuteNonQueryAsync());
            Assert.Equal("ck_drivers_capacity_not_exceeded", ex.ConstraintName);
        }
        await using (var dup = new NpgsqlCommand("""
            INSERT INTO assignments (id, organisation_id, order_id, driver_id, assignment_method, status, assigned_at, version)
            VALUES (gen_random_uuid(), @org, @order, @driver, 'Manual', 'Active', now(), 1)
            """, conn))
        {
            dup.Parameters.AddWithValue("org", dispatcher.OrganisationId);
            dup.Parameters.AddWithValue("order", order.Id);
            dup.Parameters.AddWithValue("driver", driver.Id);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => dup.ExecuteNonQueryAsync());
            Assert.Equal("ux_assignments_one_active_per_order", ex.ConstraintName);
        }
        await using (var orphan = new NpgsqlCommand("UPDATE orders SET assigned_driver_id = NULL WHERE id = @id", conn))
        {
            orphan.Parameters.AddWithValue("id", order.Id);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => orphan.ExecuteNonQueryAsync());
            Assert.Equal("ck_orders_active_has_driver", ex.ConstraintName);
        }
    }

    /// <summary>Cross-table invariants that must hold after any interleaving.</summary>
    private Task AssertInvariantsAsync(Guid org, Guid[] driverIds, Guid[] orderIds) => factory.WithDbAsync(org, async db =>
    {
        var holding = new[] { OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit };
        foreach (var id in driverIds)
        {
            var d = await db.Drivers.AsNoTracking().SingleAsync(x => x.Id == id);
            var active = await db.Assignments.CountAsync(a => a.DriverId == id && a.Status == AssignmentStatus.Active);
            var holdingOrders = await db.Orders.CountAsync(o => o.AssignedDriverId == id && holding.Contains(o.Status));
            Assert.Equal(active, d.ActiveAssignmentCount);
            Assert.Equal(holdingOrders, d.ActiveAssignmentCount);
            Assert.True(d.ActiveAssignmentCount <= d.MaximumCapacity);
        }
        foreach (var id in orderIds)
        {
            var o = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == id);
            var active = await db.Assignments.AsNoTracking().Where(a => a.OrderId == id && a.Status == AssignmentStatus.Active).ToListAsync();
            Assert.True(active.Count <= 1);
            if (holding.Contains(o.Status)) Assert.Equal(o.AssignedDriverId, Assert.Single(active).DriverId);
            else Assert.Empty(active);
        }
        return true;
    });
}
