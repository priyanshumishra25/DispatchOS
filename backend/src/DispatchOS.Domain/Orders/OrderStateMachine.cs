using System.Collections.Frozen;

namespace DispatchOS.Domain.Orders;

/// <summary>
/// The single source of truth for which order status transitions are legal.
/// <para>
/// Happy path: Pending → Assigned → EnRouteToPickup → PickedUp → InTransit → Delivered.
/// Releases (for reassignment) return an un-picked-up order to Pending. A failed order may be
/// re-queued to Pending while it has attempts remaining. Delivered and Cancelled are terminal.
/// </para>
/// </summary>
public static class OrderStateMachine
{
    private static readonly FrozenDictionary<OrderStatus, FrozenSet<OrderStatus>> Transitions =
        new Dictionary<OrderStatus, FrozenSet<OrderStatus>>
        {
            [OrderStatus.Pending] = Set(OrderStatus.Assigned, OrderStatus.Cancelled),
            [OrderStatus.Assigned] = Set(OrderStatus.EnRouteToPickup, OrderStatus.Pending, OrderStatus.Cancelled),
            [OrderStatus.EnRouteToPickup] = Set(OrderStatus.PickedUp, OrderStatus.Pending, OrderStatus.Cancelled, OrderStatus.Failed),
            [OrderStatus.PickedUp] = Set(OrderStatus.InTransit, OrderStatus.Failed),
            [OrderStatus.InTransit] = Set(OrderStatus.Delivered, OrderStatus.Failed),
            [OrderStatus.Failed] = Set(OrderStatus.Pending),
            [OrderStatus.Delivered] = Set(),
            [OrderStatus.Cancelled] = Set(),
        }.ToFrozenDictionary();

    public static bool CanTransition(OrderStatus from, OrderStatus to) => Transitions[from].Contains(to);

    public static IReadOnlyCollection<OrderStatus> AllowedFrom(OrderStatus from) => Transitions[from];

    public static bool IsTerminal(OrderStatus status) => Transitions[status].Count == 0;

    /// <summary>The order currently occupies a slot of a driver's capacity.</summary>
    public static bool HoldsDriverCapacity(OrderStatus status) =>
        status is OrderStatus.Assigned or OrderStatus.EnRouteToPickup or OrderStatus.PickedUp or OrderStatus.InTransit;

    /// <summary>The parcel is physically with the driver.</summary>
    public static bool IsLoaded(OrderStatus status) => status is OrderStatus.PickedUp or OrderStatus.InTransit;

    /// <summary>The order can be (re)assigned to another driver without a physical hand-over.</summary>
    public static bool IsReassignable(OrderStatus status) =>
        status is OrderStatus.Assigned or OrderStatus.EnRouteToPickup;

    private static FrozenSet<OrderStatus> Set(params OrderStatus[] statuses) => statuses.ToFrozenSet();
}
