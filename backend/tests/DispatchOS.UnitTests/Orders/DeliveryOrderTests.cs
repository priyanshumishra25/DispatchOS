using DispatchOS.Domain.Common;
using DispatchOS.Domain.Orders;

namespace DispatchOS.UnitTests.Orders;

public class DeliveryOrderTests
{
    private static readonly Guid DriverId = Guid.NewGuid();

    [Fact]
    public void Create_starts_pending_at_version_one_and_raises_created()
    {
        var o = TestData.Order();
        Assert.Equal(OrderStatus.Pending, o.Status);
        Assert.Equal(1, o.Version);
        Assert.IsType<OrderCreated>(Assert.Single(o.DomainEvents));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2001)]
    public void Create_rejects_invalid_weight(decimal weight)
    {
        var ex = Assert.Throws<DomainException>(() => TestData.Order(weight));
        Assert.Equal("order.invalid_weight", ex.Code);
    }

    [Fact]
    public void Create_rejects_deadline_in_the_past() =>
        Assert.Equal("order.invalid_deadline", Assert.Throws<DomainException>(() =>
            DeliveryOrder.Create(TestData.Org, "R", "C", TestData.Cbd, TestData.SurryHills, OrderPriority.Normal, 1,
                TestData.Now.AddMinutes(-1), TestData.Now)).Code);

    [Fact]
    public void Create_rejects_identical_pickup_and_dropoff() =>
        Assert.Equal("order.same_locations", Assert.Throws<DomainException>(() =>
            DeliveryOrder.Create(TestData.Org, "R", "C", TestData.Cbd, TestData.Cbd, OrderPriority.Normal, 1,
                TestData.Now.AddHours(1), TestData.Now)).Code);

    [Fact]
    public void Full_happy_path_records_every_transition_and_bumps_version()
    {
        var o = TestData.Order();
        o.Assign(DriverId, TestData.Now);
        o.StartPickup(TestData.Now);
        o.ConfirmPickup(TestData.Now);
        o.StartTransit(TestData.Now);
        o.Deliver(TestData.Now);

        Assert.Equal(OrderStatus.Delivered, o.Status);
        Assert.Equal(DriverId, o.AssignedDriverId);
        Assert.NotNull(o.DeliveredAt);
        Assert.Equal(6, o.Version);
        var changes = o.DomainEvents.OfType<OrderStatusChanged>().Select(e => e.To).ToArray();
        Assert.Equal([OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit, OrderStatus.Delivered], changes);
    }

    [Fact]
    public void Cannot_deliver_an_unassigned_order()
    {
        var o = TestData.Order();
        var ex = Assert.Throws<DomainException>(() => o.Deliver(TestData.Now));
        Assert.Equal("order.invalid_transition", ex.Code);
        Assert.Equal(DomainErrorKind.Conflict, ex.Kind);
        Assert.Equal(OrderStatus.Pending, o.Status);
        Assert.Equal(1, o.Version);
    }

    [Fact]
    public void Cannot_pick_up_a_cancelled_order()
    {
        var o = TestData.Order();
        o.Cancel("Customer request", TestData.Now);
        Assert.Throws<DomainException>(() => o.ConfirmPickup(TestData.Now));
    }

    [Fact]
    public void Cannot_release_a_delivered_order_for_reassignment()
    {
        var o = Delivered();
        Assert.Equal("order.not_releasable", Assert.Throws<DomainException>(() => o.Release("x", TestData.Now)).Code);
    }

    [Fact]
    public void Cannot_finalise_twice()
    {
        var o = Delivered();
        Assert.Throws<DomainException>(() => o.Deliver(TestData.Now));
        Assert.Throws<DomainException>(() => o.Fail("x", TestData.Now));
        Assert.Throws<DomainException>(() => o.Cancel("x", TestData.Now));
    }

    [Fact]
    public void Cannot_cancel_a_picked_up_parcel()
    {
        var o = TestData.Order();
        o.Assign(DriverId, TestData.Now);
        o.StartPickup(TestData.Now);
        o.ConfirmPickup(TestData.Now);
        Assert.Throws<DomainException>(() => o.Cancel("x", TestData.Now));
    }

    [Fact]
    public void Release_returns_to_pending_and_clears_driver()
    {
        var o = TestData.Order();
        o.Assign(DriverId, TestData.Now);
        o.StartPickup(TestData.Now);
        o.Release("Driver unavailable", TestData.Now);
        Assert.Equal(OrderStatus.Pending, o.Status);
        Assert.Null(o.AssignedDriverId);
    }

    [Fact]
    public void Failed_orders_can_be_requeued_until_attempts_are_exhausted()
    {
        var o = TestData.Order();
        for (var attempt = 1; attempt <= DeliveryOrder.MaxDeliveryAttempts; attempt++)
        {
            o.Assign(DriverId, TestData.Now);
            o.StartPickup(TestData.Now);
            o.ConfirmPickup(TestData.Now);
            o.StartTransit(TestData.Now);
            o.Fail("Customer not home", TestData.Now);
            Assert.Equal(attempt, o.AttemptCount);
            if (attempt < DeliveryOrder.MaxDeliveryAttempts) o.Requeue(TestData.Now);
        }
        Assert.Equal("order.attempts_exhausted", Assert.Throws<DomainException>(() => o.Requeue(TestData.Now)).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Fail_and_cancel_require_a_reason(string reason)
    {
        var o = TestData.Order();
        Assert.Equal("order.reason_required", Assert.Throws<DomainException>(() => o.Cancel(reason, TestData.Now)).Code);
    }

    [Fact]
    public void Stale_version_is_a_conflict()
    {
        var o = TestData.Order();
        o.Assign(DriverId, TestData.Now);
        var ex = Assert.Throws<DomainException>(() => o.EnsureVersion(1));
        Assert.Equal("order.version_mismatch", ex.Code);
        Assert.Equal(DomainErrorKind.Conflict, ex.Kind);
        o.EnsureVersion(o.Version); // current version passes
        o.EnsureVersion(null);      // optional check
    }

    [Fact]
    public void MarkDelayed_is_idempotent_and_only_after_deadline()
    {
        var o = TestData.Order();
        Assert.False(o.MarkDelayed(TestData.Now.AddHours(1)));
        Assert.True(o.MarkDelayed(TestData.Now.AddHours(3)));
        Assert.False(o.MarkDelayed(TestData.Now.AddHours(4)));
        Assert.Single(o.DomainEvents.OfType<DeliveryDelayed>());
    }

    [Fact]
    public void MarkDelayed_uses_the_simulated_clock_for_simulated_orders()
    {
        var simDeadline = new DateTimeOffset(2026, 3, 1, 22, 0, 0, TimeSpan.Zero);
        var o = DeliveryOrder.Create(TestData.Org, "SIM-1", "C", TestData.Cbd, TestData.SurryHills, OrderPriority.Normal, 1,
            TestData.Now.AddMinutes(5), TestData.Now, simulationRunId: Guid.NewGuid(), simulatedDeliverBy: simDeadline);
        // Wall-clock deadline has passed but the simulated one has not: not late.
        Assert.False(o.MarkDelayed(TestData.Now.AddHours(1), simDeadline.AddMinutes(-1)));
        Assert.True(o.MarkDelayed(TestData.Now.AddHours(1), simDeadline.AddMinutes(1)));
    }

    private static DeliveryOrder Delivered()
    {
        var o = TestData.Order();
        o.Assign(DriverId, TestData.Now);
        o.StartPickup(TestData.Now);
        o.ConfirmPickup(TestData.Now);
        o.StartTransit(TestData.Now);
        o.Deliver(TestData.Now);
        return o;
    }
}
