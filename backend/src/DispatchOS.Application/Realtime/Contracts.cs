using DispatchOS.Domain.Alerts;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;

namespace DispatchOS.Application.Realtime;

public sealed record LocationDto(string Address, double Latitude, double Longitude, string? Zone);

public sealed record OrderSummaryDto(
    Guid Id,
    string ReferenceNumber,
    string CustomerName,
    OrderStatus Status,
    OrderPriority Priority,
    decimal WeightKg,
    LocationDto Pickup,
    LocationDto Dropoff,
    Guid? AssignedDriverId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ScheduledPickupAt,
    DateTimeOffset DeliverBy,
    DateTimeOffset? AssignedAt,
    DateTimeOffset? PickedUpAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset UpdatedAt,
    bool IsDelayed,
    int AttemptCount,
    string? LastFailureReason,
    bool IsSimulated,
    DateTimeOffset? SimulatedDeliverBy,
    int Version)
{
    public static OrderSummaryDto From(DeliveryOrder o) => new(
        o.Id, o.ReferenceNumber, o.CustomerName, o.Status, o.Priority, o.WeightKg,
        new LocationDto(o.Pickup.Address, o.Pickup.Latitude, o.Pickup.Longitude, o.Pickup.Zone),
        new LocationDto(o.Dropoff.Address, o.Dropoff.Latitude, o.Dropoff.Longitude, o.Dropoff.Zone),
        o.AssignedDriverId, o.CreatedAt, o.ScheduledPickupAt, o.DeliverBy, o.AssignedAt, o.PickedUpAt,
        o.DeliveredAt, o.UpdatedAt, o.IsDelayed, o.AttemptCount, o.LastFailureReason, o.IsSimulated,
        o.SimulatedDeliverBy, o.Version);
}

public sealed record DriverSummaryDto(
    Guid Id,
    string Name,
    string CallSign,
    DriverAvailability AvailabilityStatus,
    int MaximumCapacity,
    int ActiveAssignmentCount,
    int LoadedOrderCount,
    Guid? AssignedVehicleId,
    double? LastKnownLatitude,
    double? LastKnownLongitude,
    DateTimeOffset? LastLocationUpdate,
    bool IsSimulated,
    int Version)
{
    public static DriverSummaryDto From(Driver d) => new(
        d.Id, d.Name, d.CallSign, d.AvailabilityStatus, d.MaximumCapacity, d.ActiveAssignmentCount,
        d.LoadedOrderCount, d.AssignedVehicleId, d.LastKnownLatitude, d.LastKnownLongitude,
        d.LastLocationUpdate, d.IsSimulated, d.Version);
}

public sealed record AlertDto(
    Guid Id, AlertType Type, AlertSeverity Severity, string Title, string Message, Guid? OrderId, Guid? DriverId,
    DateTimeOffset CreatedAt, DateTimeOffset? AcknowledgedAt, bool IsSimulated)
{
    public static AlertDto From(OperationalAlert a) => new(a.Id, a.Type, a.Severity, a.Title, a.Message, a.OrderId,
        a.DriverId, a.CreatedAt, a.AcknowledgedAt, a.IsSimulated);
}

/// <summary>Envelope for every sequenced real-time event pushed to clients.</summary>
public sealed record RealtimeEnvelope(
    Guid EventId, long Sequence, string Type, DateTimeOffset OccurredAt, string CorrelationId, System.Text.Json.JsonElement Payload);

/// <summary>Ephemeral, latest-wins location batch. Not sequenced: snapshots always carry current positions.</summary>
public sealed record DriverLocationBatch(DateTimeOffset GeneratedAt, IReadOnlyList<DriverLocationDto> Locations);

public sealed record DriverLocationDto(Guid DriverId, double Latitude, double Longitude, DateTimeOffset Timestamp);

public static class RealtimeEventTypes
{
    public const string OrderCreated = nameof(OrderCreated);
    public const string OrderAssigned = nameof(OrderAssigned);
    public const string OrderStatusChanged = nameof(OrderStatusChanged);
    public const string DeliveryDelayed = nameof(DeliveryDelayed);
    public const string DeliveryCompleted = nameof(DeliveryCompleted);
    public const string DriverAvailabilityChanged = nameof(DriverAvailabilityChanged);
    public const string DriverUpdated = nameof(DriverUpdated);
    public const string OperationalAlertCreated = nameof(OperationalAlertCreated);
    public const string SimulationStateChanged = nameof(SimulationStateChanged);

    public const string HubEventMethod = "event";
    public const string HubLocationsMethod = "locations";
    public const string NotifyEventsChannel = "dispatchos_events";
    public const string NotifyLocationsChannel = "dispatchos_locations";
}
