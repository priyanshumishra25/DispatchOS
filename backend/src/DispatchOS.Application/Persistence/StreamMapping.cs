using DispatchOS.Application.Common;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Alerts;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using DispatchOS.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Persistence;

/// <summary>Maps domain events to the client-facing real-time stream.</summary>
internal static class StreamMapping
{
    public static IEnumerable<PendingStreamEvent> Map(IDomainEvent e, DispatchDbContext db)
    {
        switch (e)
        {
            case OrderCreated c when Order(db, c.OrderId) is { } o:
                yield return Pending(e, RealtimeEventTypes.OrderCreated, new { order = OrderSummaryDto.From(o) });
                break;
            case OrderStatusChanged s when Order(db, s.OrderId) is { } o:
                yield return Pending(e, RealtimeEventTypes.OrderStatusChanged,
                    new { order = OrderSummaryDto.From(o), from = s.From, to = s.To, reason = s.Reason, driverId = s.DriverId });
                if (s.To == OrderStatus.Delivered)
                    yield return Pending(e, RealtimeEventTypes.DeliveryCompleted,
                        new { order = OrderSummaryDto.From(o), onTime = o.DeliveredAt <= o.DeliverBy });
                break;
            case OrderAssigned a when Order(db, a.OrderId) is { } o:
                yield return Pending(e, RealtimeEventTypes.OrderAssigned,
                    new { order = OrderSummaryDto.From(o), driverId = a.DriverId, assignmentId = a.AssignmentId, method = a.Method });
                break;
            case DeliveryDelayed d when Order(db, d.OrderId) is { } o:
                yield return Pending(e, RealtimeEventTypes.DeliveryDelayed, new { order = OrderSummaryDto.From(o) });
                break;
            case DriverAvailabilityChanged d when Driver(db, d.DriverId) is { } dr:
                yield return Pending(e, RealtimeEventTypes.DriverAvailabilityChanged,
                    new { driver = DriverSummaryDto.From(dr), from = d.From, to = d.To, reason = d.Reason });
                break;
            case DriverCreated d when Driver(db, d.DriverId) is { } dr:
                yield return Pending(e, RealtimeEventTypes.DriverUpdated, new { driver = DriverSummaryDto.From(dr) });
                break;
            case OperationalAlertCreated a when db.ChangeTracker.Entries<OperationalAlert>()
                .FirstOrDefault(x => x.Entity.Id == a.AlertId)?.Entity is { } alert:
                yield return Pending(e, RealtimeEventTypes.OperationalAlertCreated, new { alert = AlertDto.From(alert) });
                break;
            case SimulationStateChanged s:
                yield return Pending(e, RealtimeEventTypes.SimulationStateChanged,
                    new { runId = s.RunId, scenario = s.Scenario, status = s.Status, speed = s.Speed, tick = s.Tick });
                break;
        }
    }

    /// <summary>
    /// Workload changes (e.g. 1→2 active orders) do not always change availability, but clients still
    /// need them. Emit one DriverUpdated per modified driver not already covered by an availability event.
    /// </summary>
    public static IEnumerable<PendingStreamEvent> DriverUpdates(DispatchDbContext db, IReadOnlyCollection<IDomainEvent> events)
    {
        var covered = events.OfType<DriverAvailabilityChanged>().Select(e => e.DriverId)
            .Concat(events.OfType<DriverCreated>().Select(e => e.DriverId)).ToHashSet();
        var trackedColumns = new[]
        {
            nameof(Domain.Fleet.Driver.ActiveAssignmentCount), nameof(Domain.Fleet.Driver.LoadedOrderCount),
            nameof(Domain.Fleet.Driver.MaximumCapacity), nameof(Domain.Fleet.Driver.AssignedVehicleId),
            nameof(Domain.Fleet.Driver.Name),
        };
        foreach (var entry in db.ChangeTracker.Entries<Driver>())
        {
            if (entry.State != EntityState.Modified || covered.Contains(entry.Entity.Id)) continue;
            if (!trackedColumns.Any(c => entry.Property(c).IsModified)) continue;
            var at = events.Count > 0 ? events.Max(x => x.OccurredAt) : DateTimeOffset.UtcNow;
            yield return new PendingStreamEvent(entry.Entity.OrganisationId, RealtimeEventTypes.DriverUpdated,
                DispatchJson.Serialize(new { driver = DriverSummaryDto.From(entry.Entity) }), at);
        }
    }

    private static DeliveryOrder? Order(DispatchDbContext db, Guid id) =>
        db.ChangeTracker.Entries<DeliveryOrder>().FirstOrDefault(x => x.Entity.Id == id)?.Entity;

    private static Driver? Driver(DispatchDbContext db, Guid id) =>
        db.ChangeTracker.Entries<Driver>().FirstOrDefault(x => x.Entity.Id == id)?.Entity;

    private static PendingStreamEvent Pending(IDomainEvent e, string type, object payload) =>
        new(e.OrganisationId, type, DispatchJson.Serialize(payload), e.OccurredAt);
}

/// <summary>Which domain events need durable asynchronous processing via the outbox.</summary>
public static class OutboxRouting
{
    public static bool ShouldEnqueue(IDomainEvent e) => e switch
    {
        OrderStatusChanged s => s.To is OrderStatus.Failed or OrderStatus.Delivered,
        DeliveryDelayed => true,
        DriverAvailabilityChanged d => d.To == DriverAvailability.Unavailable,
        _ => false,
    };

    public static readonly IReadOnlyDictionary<string, Type> EventTypes = new Dictionary<string, Type>
    {
        [nameof(OrderStatusChanged)] = typeof(OrderStatusChanged),
        [nameof(DeliveryDelayed)] = typeof(DeliveryDelayed),
        [nameof(DriverAvailabilityChanged)] = typeof(DriverAvailabilityChanged),
    };
}
