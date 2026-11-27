using System.Net;
using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Realtime;
using DispatchOS.IntegrationTests.Infrastructure;

namespace DispatchOS.IntegrationTests;

[Collection(ApiCollection.Name)]
public class TenantIsolationTests(DispatchApiFactory factory)
{
    [Fact]
    public async Task Organisations_cannot_see_or_change_each_others_data()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var mine = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var other = await ApiClient.LoginAsync(factory, Users.OtherOrgDispatcher);
        Assert.NotEqual(mine.OrganisationId, other.OrganisationId);

        var driver = await Fleet.OnDutyDriverAsync(admin);
        var order = await Fleet.OrderAsync(mine);

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync<object>($"/api/v1/orders/{order.Id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync<object>($"/api/v1/drivers/{driver.Id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Fleet.TransitionAsync(other, order.Id, OrderAction.Cancel, "hostile")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsync<object>("/api/v1/assignments", new AssignOrderRequest(order.Id, driver.Id, order.Version))).Status);

        // Using a foreign driver on one's own order is also rejected.
        var otherOrder = await Fleet.OrderAsync(other);
        var crossAssign = await other.PostAsync<object>("/api/v1/assignments", new AssignOrderRequest(otherOrder.Id, driver.Id, otherOrder.Version));
        Assert.Equal(HttpStatusCode.NotFound, crossAssign.Status);
        Assert.Equal("driver.not_found", crossAssign.Code);

        var list = (await other.GetAsync<PagedResult<OrderSummaryDto>>("/api/v1/orders?pageSize=200")).Body!;
        Assert.DoesNotContain(list.Items, o => o.Id == order.Id);
        var audit = (await other.GetAsync<PagedResult<Application.Features.Audit.AuditEventDto>>($"/api/v1/audit?aggregateId={order.Id}")).Body!;
        Assert.Empty(audit.Items);
        var snapshot = (await other.GetAsync<Application.Features.Realtime.OperationsSnapshotDto>("/api/v1/realtime/snapshot")).Body!;
        Assert.DoesNotContain(snapshot.Orders, o => o.Id == order.Id);
        Assert.DoesNotContain(snapshot.Drivers, d => d.Id == driver.Id);

        // The order is untouched.
        var detail = (await mine.GetAsync<Application.Features.Orders.OrderDetailDto>($"/api/v1/orders/{order.Id}")).Body!;
        Assert.Equal(Domain.Orders.OrderStatus.Pending, detail.Order.Status);
    }
}
