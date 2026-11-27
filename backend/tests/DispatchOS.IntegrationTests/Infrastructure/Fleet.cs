using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Features.Fleet;
using DispatchOS.Application.Features.Orders;
using DispatchOS.Application.Features.Tracking;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;

namespace DispatchOS.IntegrationTests.Infrastructure;

/// <summary>Creates test data through the public API (no shortcuts through the database).</summary>
public static class Fleet
{
    private static string Suffix() => Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    public static async Task<DriverSummaryDto> OnDutyDriverAsync(ApiClient admin, int capacity = 2, VehicleType type = VehicleType.Car,
        double lat = -33.8700, double lng = 151.2060)
    {
        var vehicle = (await admin.PostAsync<VehicleDto>("/api/v1/vehicles", new CreateVehicleRequest($"T{Suffix()}", type, null))).Body!;
        var driver = (await admin.PostAsync<DriverSummaryDto>("/api/v1/drivers",
            new CreateDriverRequest($"Driver {Suffix()}", $"T-{Suffix()}", capacity, vehicle.Id, null))).Body!;
        var onDuty = await admin.PostAsync<DriverSummaryDto>($"/api/v1/drivers/{driver.Id}/duty-status",
            new SetDutyStatusRequest(DutyStatus.OnDuty, null, null));
        await admin.PostAsync<object>("/api/v1/tracking/locations",
            new ReportLocationsRequest([new LocationReport(driver.Id, lat, lng, DateTimeOffset.UtcNow)]));
        return onDuty.Body!;
    }

    public static CreateOrderRequest NewOrder(OrderPriority priority = OrderPriority.Normal, decimal weightKg = 3, TimeSpan? due = null) => new(
        $"Customer {Suffix()}",
        new LocationInput("1 George St, Sydney NSW", -33.8735, 151.2070, "Sydney CBD"),
        new LocationInput("10 Crown St, Surry Hills NSW", -33.8860, 151.2110, "Surry Hills"),
        priority, weightKg, DateTimeOffset.UtcNow.Add(due ?? TimeSpan.FromHours(2)), null, null, null);

    public static async Task<OrderSummaryDto> OrderAsync(ApiClient dispatcher, OrderPriority priority = OrderPriority.Normal, TimeSpan? due = null)
    {
        var r = await dispatcher.PostAsync<OrderSummaryDto>("/api/v1/orders", NewOrder(priority, due: due));
        return r.Body ?? throw new InvalidOperationException($"Order creation failed: {r.Status} {r.Problem}");
    }

    public static async Task<AssignmentResultDto> AssignAsync(ApiClient dispatcher, OrderSummaryDto order, DriverSummaryDto driver)
    {
        var r = await dispatcher.PostAsync<AssignmentResultDto>("/api/v1/assignments", new AssignOrderRequest(order.Id, driver.Id, order.Version));
        return r.Body ?? throw new InvalidOperationException($"Assignment failed: {r.Status} {r.Problem}");
    }

    public static Task<ApiResult<OrderSummaryDto>> TransitionAsync(ApiClient client, Guid orderId, OrderAction action, string? reason = null, int? version = null) =>
        client.PostAsync<OrderSummaryDto>($"/api/v1/orders/{orderId}/transitions", new OrderTransitionRequest(action, reason, version));
}
