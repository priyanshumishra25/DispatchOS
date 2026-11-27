using System.Net;
using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Features.Orders;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using DispatchOS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.IntegrationTests;

[Collection(ApiCollection.Name)]
public class OrderWorkflowTests(DispatchApiFactory factory)
{
    [Fact]
    public async Task Complete_delivery_lifecycle_is_persisted_and_audited()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var driver = await Fleet.OnDutyDriverAsync(admin, capacity: 1);
        var order = await Fleet.OrderAsync(dispatcher, OrderPriority.High);
        Assert.Equal(OrderStatus.Pending, order.Status);

        var assigned = await Fleet.AssignAsync(dispatcher, order, driver);
        Assert.Equal(OrderStatus.Assigned, assigned.Order.Status);
        Assert.Equal(DriverAvailability.Assigned, assigned.Driver.AvailabilityStatus);
        Assert.Equal(1, assigned.Driver.ActiveAssignmentCount);

        foreach (var action in new[] { OrderAction.StartPickup, OrderAction.ConfirmPickup, OrderAction.StartTransit, OrderAction.Deliver })
            Assert.Equal(HttpStatusCode.OK, (await Fleet.TransitionAsync(dispatcher, order.Id, action)).Status);

        var detail = (await dispatcher.GetAsync<OrderDetailDto>($"/api/v1/orders/{order.Id}")).Body!;
        Assert.Equal(OrderStatus.Delivered, detail.Order.Status);
        Assert.Empty(detail.AllowedActions);
        Assert.Equal(["order.created", "order.assigned", "order.enroutetopickup", "order.pickedup", "order.intransit", "order.delivered"],
            detail.Timeline.Select(t => t.Action));
        Assert.All(detail.Timeline, t => Assert.Equal($"user:{Users.Dispatcher}", t.Actor));
        var history = Assert.Single(detail.Assignments);
        Assert.Equal(AssignmentStatus.Completed, history.Status);

        var after = (await dispatcher.GetAsync<Application.Features.Fleet.DriverDetailDto>($"/api/v1/drivers/{driver.Id}")).Body!;
        Assert.Equal(0, after.Driver.ActiveAssignmentCount);
        Assert.Equal(DriverAvailability.Available, after.Driver.AvailabilityStatus);
        Assert.Equal(1, after.Performance.Delivered);
    }

    [Fact]
    public async Task Invalid_transitions_return_409_with_stable_codes()
    {
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var order = await Fleet.OrderAsync(dispatcher);
        var deliver = await Fleet.TransitionAsync(dispatcher, order.Id, OrderAction.Deliver);
        Assert.Equal(HttpStatusCode.Conflict, deliver.Status);
        Assert.Equal("order.invalid_transition", deliver.Code);

        Assert.Equal(HttpStatusCode.OK, (await Fleet.TransitionAsync(dispatcher, order.Id, OrderAction.Cancel, "Customer cancelled")).Status);
        var pickup = await Fleet.TransitionAsync(dispatcher, order.Id, OrderAction.ConfirmPickup);
        Assert.Equal(HttpStatusCode.Conflict, pickup.Status);
        Assert.Equal("application/problem+json", pickup.Raw.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Delivered_order_cannot_be_reassigned()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var (d1, d2) = (await Fleet.OnDutyDriverAsync(admin), await Fleet.OnDutyDriverAsync(admin));
        var order = await Fleet.OrderAsync(dispatcher);
        await Fleet.AssignAsync(dispatcher, order, d1);
        foreach (var a in new[] { OrderAction.StartPickup, OrderAction.ConfirmPickup, OrderAction.StartTransit, OrderAction.Deliver })
            await Fleet.TransitionAsync(dispatcher, order.Id, a);
        var current = (await dispatcher.GetAsync<OrderDetailDto>($"/api/v1/orders/{order.Id}")).Body!.Order;
        var r = await dispatcher.PostAsync<object>($"/api/v1/orders/{order.Id}/reassign", new ReassignOrderRequest(d2.Id, current.Version, null));
        Assert.Equal(HttpStatusCode.Conflict, r.Status);
        Assert.Equal("order.not_reassignable", r.Code);
    }

    [Fact]
    public async Task Reassignment_moves_capacity_between_drivers_atomically()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var (d1, d2) = (await Fleet.OnDutyDriverAsync(admin), await Fleet.OnDutyDriverAsync(admin));
        var order = await Fleet.OrderAsync(dispatcher);
        var first = await Fleet.AssignAsync(dispatcher, order, d1);
        var moved = await dispatcher.PostAsync<AssignmentResultDto>($"/api/v1/orders/{order.Id}/reassign",
            new ReassignOrderRequest(d2.Id, first.Order.Version, "Closer driver available"));
        Assert.Equal(HttpStatusCode.OK, moved.Status);
        Assert.Equal(d2.Id, moved.Body!.Order.AssignedDriverId);

        await factory.WithDbAsync(dispatcher.OrganisationId, async db =>
        {
            var drivers = await db.Drivers.AsNoTracking().Where(d => d.Id == d1.Id || d.Id == d2.Id).ToDictionaryAsync(d => d.Id);
            Assert.Equal(0, drivers[d1.Id].ActiveAssignmentCount);
            Assert.Equal(1, drivers[d2.Id].ActiveAssignmentCount);
            var statuses = await db.Assignments.AsNoTracking().Where(a => a.OrderId == order.Id).OrderBy(a => a.AssignedAt).Select(a => a.Status).ToListAsync();
            Assert.Equal([AssignmentStatus.Released, AssignmentStatus.Active], statuses);
            return true;
        });
    }

    [Fact]
    public async Task Validation_errors_are_returned_per_field()
    {
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var bad = Fleet.NewOrder() with { CustomerName = "", WeightKg = -5, DeliverBy = DateTimeOffset.UtcNow.AddHours(-1) };
        var r = await dispatcher.PostAsync<object>("/api/v1/orders", bad);
        Assert.Equal(HttpStatusCode.BadRequest, r.Status);
        var errors = r.Problem!.Value.GetProperty("errors");
        Assert.True(errors.TryGetProperty("CustomerName", out _));
        Assert.True(errors.TryGetProperty("WeightKg", out _));
        Assert.True(errors.TryGetProperty("DeliverBy", out _));
    }

    [Fact]
    public async Task Listing_supports_pagination_filtering_and_search()
    {
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var created = new List<OrderSummaryDto>();
        for (var i = 0; i < 3; i++) created.Add(await Fleet.OrderAsync(dispatcher, OrderPriority.Urgent));

        var page = (await dispatcher.GetAsync<PagedResult<OrderSummaryDto>>("/api/v1/orders?priority=Urgent&pageSize=2&page=1")).Body!;
        Assert.Equal(2, page.Items.Count);
        Assert.True(page.TotalCount >= 3);
        Assert.All(page.Items, o => Assert.Equal(OrderPriority.Urgent, o.Priority));

        var search = (await dispatcher.GetAsync<PagedResult<OrderSummaryDto>>($"/api/v1/orders?search={created[1].ReferenceNumber}")).Body!;
        Assert.Equal(created[1].Id, Assert.Single(search.Items).Id);

        var oversized = (await dispatcher.GetAsync<PagedResult<OrderSummaryDto>>("/api/v1/orders?pageSize=100000")).Body!;
        Assert.Equal(Paging.MaxPageSize, oversized.PageSize);
    }

    [Fact]
    public async Task Marking_a_driver_unavailable_releases_unpicked_work_for_reassignment()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var driver = await Fleet.OnDutyDriverAsync(admin, capacity: 2);
        var order = await Fleet.OrderAsync(dispatcher);
        await Fleet.AssignAsync(dispatcher, order, driver);

        var r = await dispatcher.PostAsync<DriverSummaryDto>($"/api/v1/drivers/{driver.Id}/duty-status",
            new { status = "Unavailable", reason = "Flat tyre" });
        Assert.Equal(HttpStatusCode.OK, r.Status);
        Assert.Equal(DriverAvailability.Unavailable, r.Body!.AvailabilityStatus);
        Assert.Equal(0, r.Body.ActiveAssignmentCount);
        var released = (await dispatcher.GetAsync<OrderDetailDto>($"/api/v1/orders/{order.Id}")).Body!;
        Assert.Equal(OrderStatus.Pending, released.Order.Status);
        Assert.Null(released.Order.AssignedDriverId);
    }

    [Fact]
    public async Task Recommendations_explain_the_ranking_and_auto_assign_uses_it()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        // Offset slightly so these test drivers are distinguishable from others at the same point.
        var near = await Fleet.OnDutyDriverAsync(admin, lat: -33.87351, lng: 151.20701);
        var order = await Fleet.OrderAsync(dispatcher, OrderPriority.Urgent);

        var rec = (await dispatcher.GetAsync<DispatchRecommendationDto>($"/api/v1/dispatch/recommendations/{order.Id}")).Body!;
        Assert.NotNull(rec.Selected);
        Assert.NotEmpty(rec.Assumptions);
        Assert.Contains(rec.Ranked, c => c.DriverId == near.Id);
        Assert.Equal(rec.Ranked.Max(c => c.Score), rec.Selected!.Score);

        var auto = await dispatcher.PostAsync<AssignmentResultDto>("/api/v1/dispatch/auto-assign", new AutoAssignRequest(order.Id, order.Version));
        Assert.Equal(HttpStatusCode.Created, auto.Status);
        Assert.NotNull(auto.Body!.Score);
        await factory.WithDbAsync(dispatcher.OrganisationId, async db =>
        {
            var a = await db.Assignments.AsNoTracking().SingleAsync(x => x.OrderId == order.Id && x.Status == AssignmentStatus.Active);
            Assert.Equal(AssignmentMethod.Automatic, a.AssignmentMethod);
            Assert.Contains("distanceScore", a.Explanation);
            return true;
        });
    }
}
