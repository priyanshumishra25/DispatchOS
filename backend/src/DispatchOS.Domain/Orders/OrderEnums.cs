namespace DispatchOS.Domain.Orders;

public enum OrderStatus
{
    Pending,
    Assigned,
    EnRouteToPickup,
    PickedUp,
    InTransit,
    Delivered,
    Failed,
    Cancelled,
}

public enum OrderPriority
{
    Low,
    Normal,
    High,
    Urgent,
}
