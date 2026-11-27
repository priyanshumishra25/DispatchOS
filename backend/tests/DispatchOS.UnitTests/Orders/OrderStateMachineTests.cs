using DispatchOS.Domain.Orders;

namespace DispatchOS.UnitTests.Orders;

public class OrderStateMachineTests
{
    public static TheoryData<OrderStatus, OrderStatus> Valid => new()
    {
        { OrderStatus.Pending, OrderStatus.Assigned },
        { OrderStatus.Pending, OrderStatus.Cancelled },
        { OrderStatus.Assigned, OrderStatus.EnRouteToPickup },
        { OrderStatus.Assigned, OrderStatus.Pending },
        { OrderStatus.Assigned, OrderStatus.Cancelled },
        { OrderStatus.EnRouteToPickup, OrderStatus.PickedUp },
        { OrderStatus.EnRouteToPickup, OrderStatus.Pending },
        { OrderStatus.EnRouteToPickup, OrderStatus.Cancelled },
        { OrderStatus.EnRouteToPickup, OrderStatus.Failed },
        { OrderStatus.PickedUp, OrderStatus.InTransit },
        { OrderStatus.PickedUp, OrderStatus.Failed },
        { OrderStatus.InTransit, OrderStatus.Delivered },
        { OrderStatus.InTransit, OrderStatus.Failed },
        { OrderStatus.Failed, OrderStatus.Pending },
    };

    [Theory]
    [MemberData(nameof(Valid))]
    public void Allows_documented_transitions(OrderStatus from, OrderStatus to) =>
        Assert.True(OrderStateMachine.CanTransition(from, to));

    [Fact]
    public void Rejects_every_transition_not_in_the_table()
    {
        var valid = Valid.Select(r => ((OrderStatus)r[0], (OrderStatus)r[1])).ToHashSet();
        foreach (var from in Enum.GetValues<OrderStatus>())
        foreach (var to in Enum.GetValues<OrderStatus>())
            Assert.Equal(valid.Contains((from, to)), OrderStateMachine.CanTransition(from, to));
    }

    [Theory]
    [InlineData(OrderStatus.Delivered)]
    [InlineData(OrderStatus.Cancelled)]
    public void Delivered_and_cancelled_are_terminal(OrderStatus status)
    {
        Assert.True(OrderStateMachine.IsTerminal(status));
        Assert.Empty(OrderStateMachine.AllowedFrom(status));
    }

    [Theory]
    [InlineData(OrderStatus.Delivered, OrderStatus.InTransit)]
    [InlineData(OrderStatus.InTransit, OrderStatus.PickedUp)]
    [InlineData(OrderStatus.PickedUp, OrderStatus.EnRouteToPickup)]
    [InlineData(OrderStatus.PickedUp, OrderStatus.Pending)]
    [InlineData(OrderStatus.Delivered, OrderStatus.Pending)]
    public void Rejects_backward_transitions(OrderStatus from, OrderStatus to) =>
        Assert.False(OrderStateMachine.CanTransition(from, to));

    [Fact]
    public void Capacity_is_held_only_while_a_driver_owns_the_order()
    {
        var holding = Enum.GetValues<OrderStatus>().Where(OrderStateMachine.HoldsDriverCapacity).ToArray();
        Assert.Equal([OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit], holding);
    }
}
