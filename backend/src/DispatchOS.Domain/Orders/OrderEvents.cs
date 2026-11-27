using DispatchOS.Domain.Common;

namespace DispatchOS.Domain.Orders;

public sealed record OrderCreated(
    Guid OrganisationId, Guid OrderId, string ReferenceNumber, OrderPriority Priority, DateTimeOffset OccurredAt)
    : IAuditableEvent
{
    public string AggregateType => "Order";
    public Guid AggregateId => OrderId;
    public string Action => "order.created";
    public string? PreviousState => null;
    public string? NewState => nameof(OrderStatus.Pending);
}

public sealed record OrderStatusChanged(
    Guid OrganisationId,
    Guid OrderId,
    string ReferenceNumber,
    OrderStatus From,
    OrderStatus To,
    Guid? DriverId,
    string? Reason,
    DateTimeOffset OccurredAt) : IAuditableEvent
{
    public string AggregateType => "Order";
    public Guid AggregateId => OrderId;
    public string Action => $"order.{To.ToString().ToLowerInvariant()}";
    public string? PreviousState => From.ToString();
    public string? NewState => To.ToString();
}

/// <summary>Raised alongside the Pending→Assigned status change; carries the dispatch details.</summary>
public sealed record OrderAssigned(
    Guid OrganisationId, Guid OrderId, Guid DriverId, Guid AssignmentId, string Method, DateTimeOffset OccurredAt)
    : IDomainEvent;

public sealed record DeliveryDelayed(
    Guid OrganisationId, Guid OrderId, string ReferenceNumber, Guid? DriverId, DateTimeOffset DeliverBy, DateTimeOffset OccurredAt)
    : IAuditableEvent
{
    public string AggregateType => "Order";
    public Guid AggregateId => OrderId;
    public string Action => "order.delayed";
    public string? PreviousState => "OnTime";
    public string? NewState => "Delayed";
}
