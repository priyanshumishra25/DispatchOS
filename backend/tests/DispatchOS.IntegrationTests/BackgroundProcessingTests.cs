using DispatchOS.Application.Background;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Domain.Alerts;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Orders;
using DispatchOS.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchOS.IntegrationTests;

[Collection(ApiCollection.Name)]
public class BackgroundProcessingTests(DispatchApiFactory factory)
{
    private static async Task DrainAsync(IServiceProvider services, int rounds = 10)
    {
        var processor = ActivatorUtilities.CreateInstance<OutboxProcessor>(services);
        for (var i = 0; i < rounds && await processor.ProcessBatchAsync(CancellationToken.None) > 0; i++) { }
    }

    [Fact]
    public async Task Delivery_produces_a_durable_outbox_message_processed_exactly_once()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var driver = await Fleet.OnDutyDriverAsync(admin);
        var order = await Fleet.OrderAsync(dispatcher);
        await Fleet.AssignAsync(dispatcher, order, driver);
        foreach (var a in new[] { OrderAction.StartPickup, OrderAction.ConfirmPickup, OrderAction.StartTransit, OrderAction.Deliver })
            await Fleet.TransitionAsync(dispatcher, order.Id, a);

        // Written in the same transaction as the delivery.
        var messageId = await factory.WithDbAsync(dispatcher.OrganisationId, db => db.OutboxMessages.AsNoTracking()
            .Where(m => m.Type == nameof(OrderStatusChanged) && EF.Functions.JsonContains(m.Payload, $"{{\"orderId\":\"{order.Id}\",\"to\":\"Delivered\"}}"))
            .Select(m => m.Id).SingleAsync());

        await DrainAsync(factory.Services);
        // Simulate a redelivery after a crash between handling and marking processed.
        await factory.WithDbAsync(dispatcher.OrganisationId, db =>
            db.Database.ExecuteSqlAsync($"UPDATE outbox_messages SET processed_at = NULL WHERE id = {messageId}"));
        await DrainAsync(factory.Services);

        await factory.WithDbAsync(dispatcher.OrganisationId, async db =>
        {
            Assert.Equal(1, await db.CustomerNotifications.CountAsync(n => n.OrderId == order.Id && n.Template == "delivered"));
            Assert.Equal("simulated", (await db.CustomerNotifications.FirstAsync(n => n.OrderId == order.Id)).Channel);
            Assert.NotNull((await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == messageId)).ProcessedAt);
            return true;
        });
    }

    [Fact]
    public async Task Failed_delivery_raises_a_single_alert()
    {
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var driver = await Fleet.OnDutyDriverAsync(admin);
        var order = await Fleet.OrderAsync(dispatcher);
        await Fleet.AssignAsync(dispatcher, order, driver);
        await Fleet.TransitionAsync(dispatcher, order.Id, OrderAction.StartPickup);
        await Fleet.TransitionAsync(dispatcher, order.Id, OrderAction.Fail, "Address inaccessible");
        await DrainAsync(factory.Services);
        await DrainAsync(factory.Services);

        await factory.WithDbAsync(dispatcher.OrganisationId, async db =>
        {
            var alert = await db.Alerts.AsNoTracking().SingleAsync(a => a.OrderId == order.Id);
            Assert.Equal(AlertType.DeliveryFailed, alert.Type);
            Assert.Contains("Address inaccessible", alert.Message);
            // The alert is itself a sequenced real-time event.
            Assert.True(await db.StreamEvents.AnyAsync(e => e.Type == "OperationalAlertCreated" &&
                EF.Functions.JsonContains(e.Payload, $"{{\"alert\":{{\"id\":\"{alert.Id}\"}}}}")));
            return true;
        });
    }

    [Fact]
    public async Task Failing_handler_backs_off_then_parks_the_message()
    {
        FailingHandler.TargetOrder = Guid.Empty;
        await using var app = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Workers:OutboxMaxAttempts", "2");
            b.ConfigureTestServices(s => s.AddScoped<IOutboxHandler, FailingHandler>());
        });
        var admin = await ApiClient.LoginAsync(factory, Users.Admin);
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var driver = await Fleet.OnDutyDriverAsync(admin);
        var order = await Fleet.OrderAsync(dispatcher);
        FailingHandler.TargetOrder = order.Id;
        await Fleet.AssignAsync(dispatcher, order, driver);
        await Fleet.TransitionAsync(dispatcher, order.Id, OrderAction.StartPickup);
        await Fleet.TransitionAsync(dispatcher, order.Id, OrderAction.Fail, "Recipient refused delivery");

        var processor = ActivatorUtilities.CreateInstance<OutboxProcessor>(app.Services);
        Task<Application.Persistence.Records.OutboxMessage> Target() => factory.WithDbAsync(dispatcher.OrganisationId, db => db.OutboxMessages.AsNoTracking()
            .SingleAsync(m => m.Type == nameof(OrderStatusChanged) && EF.Functions.JsonContains(m.Payload, $"{{\"orderId\":\"{order.Id}\",\"to\":\"Failed\"}}")));
        // Other tests may have left messages ahead of ours in the queue; drain until ours is attempted.
        for (var i = 0; i < 50 && (await Target()).Attempts == 0; i++) await processor.ProcessBatchAsync(CancellationToken.None);
        var first = await Target();
        Assert.Equal(1, first.Attempts);
        Assert.Contains("Simulated handler failure", first.LastError);
        Assert.True(first.AvailableAt > DateTimeOffset.UtcNow, "Retry must be scheduled in the future (backoff)");
        Assert.Null(first.FailedAt);

        // Make it due again and fail the final attempt.
        await factory.WithDbAsync(dispatcher.OrganisationId, db =>
            db.Database.ExecuteSqlAsync($"UPDATE outbox_messages SET available_at = now() WHERE id = {first.Id}"));
        await processor.ProcessBatchAsync(CancellationToken.None);
        var parked = await factory.WithDbAsync(dispatcher.OrganisationId, db => db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == first.Id));
        Assert.Equal(2, parked.Attempts);
        Assert.NotNull(parked.FailedAt);
        Assert.Null(parked.ProcessedAt);
        FailingHandler.TargetOrder = Guid.Empty;
    }

    [Fact]
    public async Task Late_delivery_monitor_flags_overdue_orders_once()
    {
        var dispatcher = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var order = await Fleet.OrderAsync(dispatcher, OrderPriority.Urgent, due: TimeSpan.FromSeconds(1.5));
        await Task.Delay(TimeSpan.FromSeconds(2));
        var monitor = ActivatorUtilities.CreateInstance<LateDeliveryMonitor>(factory.Services);
        Assert.True(await monitor.DetectAsync(CancellationToken.None) >= 1);
        await monitor.DetectAsync(CancellationToken.None);
        await DrainAsync(factory.Services);

        await factory.WithDbAsync(dispatcher.OrganisationId, async db =>
        {
            Assert.True((await db.Orders.AsNoTracking().SingleAsync(o => o.Id == order.Id)).IsDelayed);
            Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.AggregateId == order.Id && a.Action == "order.delayed"));
            var alert = await db.Alerts.AsNoTracking().SingleAsync(a => a.OrderId == order.Id);
            Assert.Equal(AlertType.DeliveryDelayed, alert.Type);
            Assert.Equal(AlertSeverity.Critical, alert.Severity); // urgent order
            return true;
        });
    }

    public sealed class FailingHandler : IOutboxHandler
    {
        public static Guid TargetOrder { get; set; }
        public string Name => "test.failing";
        public bool CanHandle(IDomainEvent e) => e is OrderStatusChanged s && s.OrderId == TargetOrder;
        public Task HandleAsync(IDomainEvent e, Guid messageId, CancellationToken ct) => throw new InvalidOperationException("Simulated handler failure");
    }
}
