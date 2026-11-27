using DispatchOS.Application.Features.Analytics;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.IntegrationTests.Infrastructure;

namespace DispatchOS.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AnalyticsTests(DispatchApiFactory factory)
{
    [Fact]
    public async Task Analytics_reflect_persisted_deliveries()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var before = (await dispatcher.GetAsync<OverviewDto>("/api/v1/analytics/overview")).Body!;

        var driver = await Fleet.OnDutyDriverAsync(admin);
        var order = await Fleet.OrderAsync(dispatcher);
        await Fleet.AssignAsync(dispatcher, order, driver);
        foreach (var a in new[] { OrderAction.StartPickup, OrderAction.ConfirmPickup, OrderAction.StartTransit, OrderAction.Deliver })
            await Fleet.TransitionAsync(dispatcher, order.Id, a);

        var after = (await dispatcher.GetAsync<OverviewDto>("/api/v1/analytics/overview")).Body!;
        Assert.Equal(before.DeliveredInWindow + 1, after.DeliveredInWindow);
        Assert.NotNull(after.OnTimeRate);

        var trends = (await dispatcher.GetAsync<TrendsDto>("/api/v1/analytics/trends?bucket=hour")).Body!;
        Assert.True(trends.Points.Sum(p => p.Delivered) >= 1);
        Assert.True(trends.Points.Count >= 24);

        var util = (await dispatcher.GetAsync<UtilisationDto>("/api/v1/analytics/utilisation")).Body!;
        var mine = Assert.Single(util.Drivers, d => d.DriverId == driver.Id);
        Assert.Equal(1, mine.Delivered);
        Assert.InRange(mine.Utilisation, 0, 1);

        var status = (await dispatcher.GetAsync<List<StatusCountDto>>("/api/v1/analytics/orders-by-status")).Body!;
        Assert.Contains(status, s => s.Status == "Delivered" && s.Count >= 1);
    }

    [Fact]
    public async Task Invalid_ranges_are_rejected()
    {
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var r = await dispatcher.GetAsync<object>("/api/v1/analytics/trends?bucket=minute&from=2020-01-01T00:00:00Z&to=2026-01-01T00:00:00Z");
        Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, r.Status);
        Assert.Equal("analytics.range_too_large", r.Code);
    }
}
