using DispatchOS.Application.Features.Alerts;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Persistence.Records;
using DispatchOS.Domain.Alerts;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Background;

internal sealed class DeliveryFailedAlertHandler(DispatchDbContext db, AlertService alerts, TimeProvider clock) : IOutboxHandler
{
    public string Name => "alert.delivery-failed";
    public bool CanHandle(IDomainEvent e) => e is OrderStatusChanged { To: OrderStatus.Failed };

    public async Task HandleAsync(IDomainEvent e, Guid messageId, CancellationToken ct)
    {
        var s = (OrderStatusChanged)e;
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == s.OrderId, ct);
        if (order is null) return;
        var exhausted = order.AttemptCount >= DeliveryOrder.MaxDeliveryAttempts;
        await alerts.RaiseIfNewAsync(OperationalAlert.Raise(s.OrganisationId, AlertType.DeliveryFailed,
            exhausted ? AlertSeverity.Critical : AlertSeverity.Warning,
            $"Delivery failed: {s.ReferenceNumber}",
            $"{s.Reason ?? "No reason given"}. Attempt {order.AttemptCount} of {DeliveryOrder.MaxDeliveryAttempts}." +
            (exhausted ? " No attempts remain." : " The order can be re-queued."),
            $"order-failed:{s.OrderId}:{order.AttemptCount}", clock.GetUtcNow(), s.OrderId, s.DriverId, order.IsSimulated), ct);
    }
}

internal sealed class DeliveryDelayedAlertHandler(DispatchDbContext db, AlertService alerts, TimeProvider clock) : IOutboxHandler
{
    public string Name => "alert.delivery-delayed";
    public bool CanHandle(IDomainEvent e) => e is DeliveryDelayed;

    public async Task HandleAsync(IDomainEvent e, Guid messageId, CancellationToken ct)
    {
        var d = (DeliveryDelayed)e;
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == d.OrderId, ct);
        if (order is null || !order.IsActive) return;
        await alerts.RaiseIfNewAsync(OperationalAlert.Raise(d.OrganisationId, AlertType.DeliveryDelayed,
            order.Priority >= OrderPriority.High ? AlertSeverity.Critical : AlertSeverity.Warning,
            $"Late: {d.ReferenceNumber}",
            $"Order {d.ReferenceNumber} ({order.Priority}) passed its deadline while {order.Status}.",
            $"order-delayed:{d.OrderId}", clock.GetUtcNow(), d.OrderId, d.DriverId, order.IsSimulated), ct);
    }
}

internal sealed class DriverUnavailableAlertHandler(DispatchDbContext db, AlertService alerts, TimeProvider clock) : IOutboxHandler
{
    public string Name => "alert.driver-unavailable";
    public bool CanHandle(IDomainEvent e) => e is DriverAvailabilityChanged { To: DriverAvailability.Unavailable };

    public async Task HandleAsync(IDomainEvent e, Guid messageId, CancellationToken ct)
    {
        var d = (DriverAvailabilityChanged)e;
        var driver = await db.Drivers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == d.DriverId, ct);
        if (driver is null) return;
        var breakdown = d.Reason?.Contains("breakdown", StringComparison.OrdinalIgnoreCase) == true;
        await alerts.RaiseIfNewAsync(OperationalAlert.Raise(d.OrganisationId,
            breakdown ? AlertType.VehicleBreakdown : AlertType.DriverUnavailable,
            breakdown ? AlertSeverity.Critical : AlertSeverity.Info,
            breakdown ? $"Vehicle breakdown: {d.CallSign}" : $"Driver unavailable: {d.CallSign}",
            $"{d.CallSign} is unavailable ({d.Reason ?? "no reason given"}). Unpicked work was returned to the queue.",
            $"driver-unavailable:{d.DriverId}:{messageId}", clock.GetUtcNow(), null, d.DriverId, driver.IsSimulated), ct);
    }
}

/// <summary>
/// Produces customer notifications for delivered and failed orders. DispatchOS does not send real
/// messages: notifications are recorded with channel "simulated". The unique index on
/// (source_message_id, template) makes the handler idempotent even without the dedup table.
/// </summary>
internal sealed class CustomerNotificationHandler(DispatchDbContext db, TimeProvider clock) : IOutboxHandler
{
    public string Name => "notify.customer";
    public bool CanHandle(IDomainEvent e) => e is OrderStatusChanged { To: OrderStatus.Delivered or OrderStatus.Failed };

    public async Task HandleAsync(IDomainEvent e, Guid messageId, CancellationToken ct)
    {
        var s = (OrderStatusChanged)e;
        var template = s.To == OrderStatus.Delivered ? "delivered" : "delivery-failed";
        if (await db.CustomerNotifications.AnyAsync(n => n.SourceMessageId == messageId && n.Template == template, ct)) return;
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == s.OrderId, ct);
        if (order is null) return;
        db.CustomerNotifications.Add(new CustomerNotification
        {
            Id = Guid.CreateVersion7(),
            OrganisationId = s.OrganisationId,
            OrderId = s.OrderId,
            Channel = "simulated",
            Template = template,
            Message = s.To == OrderStatus.Delivered
                ? $"Hi {order.CustomerName}, your order {order.ReferenceNumber} has been delivered."
                : $"Hi {order.CustomerName}, we couldn't deliver {order.ReferenceNumber} today. We'll try again soon.",
            SourceMessageId = messageId,
            CreatedAt = clock.GetUtcNow(),
        });
    }
}
