using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Features.Dispatch;

public enum OrderAction
{
    StartPickup,
    ConfirmPickup,
    StartTransit,
    Deliver,
    Fail,
    Cancel,
    Release,
    Requeue,
}

/// <summary>
/// Applies order transitions together with their driver and assignment side effects. Must run
/// inside a transaction (see <see cref="TransactionRunner"/>).
/// <para>
/// Locking protocol (deadlock avoidance): the driver row is locked with <c>SELECT … FOR UPDATE</c>
/// BEFORE the order row is written. Every workflow follows driver → order, so lock acquisition
/// order is consistent. The order itself is protected optimistically by its <c>version</c> column.
/// </para>
/// </summary>
public sealed class OrderWorkflow(DispatchDbContext db, TimeProvider clock)
{
    public DateTimeOffset Now => clock.GetUtcNow();

    public async Task<DeliveryOrder> LoadOrderAsync(Guid orderId, CancellationToken ct) =>
        await db.Orders.SingleOrDefaultAsync(o => o.Id == orderId, ct)
        ?? throw DomainException.NotFound("order", orderId);

    /// <summary>
    /// Locks the driver row for the remainder of the transaction and returns its latest committed
    /// state. Scoped to the current organisation explicitly (raw SQL bypasses query filters).
    /// </summary>
    public async Task<Driver> LockDriverAsync(Guid driverId, CancellationToken ct)
    {
        var org = db.Context.RequiredOrganisationId;
        var tracked = db.ChangeTracker.Entries<Driver>().FirstOrDefault(e => e.Entity.Id == driverId);
        var driver = await db.Drivers
            .FromSql($"SELECT * FROM drivers WHERE id = {driverId} AND organisation_id = {org} FOR UPDATE")
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(ct)
            ?? throw DomainException.NotFound("driver", driverId);
        // If the entity was already tracked, EF returned the tracked instance; refresh it from the locked row.
        if (tracked is not null) await tracked.ReloadAsync(ct);
        return driver;
    }

    public async Task<Vehicle?> LoadVehicleAsync(Guid? vehicleId, CancellationToken ct) =>
        vehicleId is null ? null : await db.Vehicles.SingleOrDefaultAsync(v => v.Id == vehicleId, ct);

    /// <summary>Assigns a pending order to a driver, enforcing availability, capacity and vehicle rules.</summary>
    public async Task<Assignment> AssignAsync(DeliveryOrder order, Guid driverId, AssignmentMethod method,
        double? score, string? explanation, CancellationToken ct)
    {
        if (order.Status != OrderStatus.Pending)
            throw DomainException.Conflict("order.not_assignable",
                $"Order {order.ReferenceNumber} is {order.Status} and cannot be assigned.");

        var driver = await LockDriverAsync(driverId, ct);
        var vehicle = await LoadVehicleAsync(driver.AssignedVehicleId, ct);
        var now = Now;

        driver.ReserveCapacity(order.WeightKg, vehicle, now);
        order.Assign(driver.Id, now);
        var assignment = Assignment.Open(order.OrganisationId, order.Id, driver.Id, db.Context.UserId, method, now, score, explanation);
        db.Assignments.Add(assignment);
        order.RaiseAssigned(assignment, method.ToString(), now);
        return assignment;
    }

    /// <summary>Applies a lifecycle action, keeping driver workload and assignment history consistent.</summary>
    public async Task ApplyAsync(DeliveryOrder order, OrderAction action, string? reason, CancellationToken ct,
        DateTimeOffset? simulatedNow = null)
    {
        var wasLoaded = OrderStateMachine.IsLoaded(order.Status);
        var heldCapacity = OrderStateMachine.HoldsDriverCapacity(order.Status);
        var driver = order.AssignedDriverId is { } d && heldCapacity ? await LockDriverAsync(d, ct) : null;
        var now = Now;

        switch (action)
        {
            case OrderAction.StartPickup:
                order.StartPickup(now);
                break;
            case OrderAction.ConfirmPickup:
                order.ConfirmPickup(now);
                driver?.MarkLoaded(now);
                break;
            case OrderAction.StartTransit:
                order.StartTransit(now);
                break;
            case OrderAction.Deliver:
                order.Deliver(now, simulatedNow);
                await CloseAssignmentAsync(order, AssignmentStatus.Completed, null, ct);
                driver?.ReleaseCapacity(wasLoaded, now);
                break;
            case OrderAction.Fail:
                order.Fail(reason ?? "", now);
                await CloseAssignmentAsync(order, AssignmentStatus.Failed, reason, ct);
                driver?.ReleaseCapacity(wasLoaded, now);
                break;
            case OrderAction.Cancel:
                order.Cancel(reason ?? "", now);
                if (heldCapacity)
                {
                    await CloseAssignmentAsync(order, AssignmentStatus.Cancelled, reason, ct);
                    driver?.ReleaseCapacity(wasLoaded, now);
                }
                break;
            case OrderAction.Release:
                order.Release(reason ?? "Released by dispatcher", now);
                await CloseAssignmentAsync(order, AssignmentStatus.Released, reason, ct);
                driver?.ReleaseCapacity(false, now);
                break;
            case OrderAction.Requeue:
                order.Requeue(now);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    private async Task CloseAssignmentAsync(DeliveryOrder order, AssignmentStatus outcome, string? reason, CancellationToken ct)
    {
        var active = await db.Assignments.SingleOrDefaultAsync(
            a => a.OrderId == order.Id && a.Status == AssignmentStatus.Active, ct);
        active?.Close(outcome, Now, reason);
    }

    public static IReadOnlyList<string> AllowedActions(DeliveryOrder o) => o.Status switch
    {
        OrderStatus.Pending => ["Assign", nameof(OrderAction.Cancel)],
        OrderStatus.Assigned => [nameof(OrderAction.StartPickup), "Reassign", nameof(OrderAction.Release), nameof(OrderAction.Cancel)],
        OrderStatus.EnRouteToPickup => [nameof(OrderAction.ConfirmPickup), "Reassign", nameof(OrderAction.Release), nameof(OrderAction.Cancel), nameof(OrderAction.Fail)],
        OrderStatus.PickedUp => [nameof(OrderAction.StartTransit), nameof(OrderAction.Fail)],
        OrderStatus.InTransit => [nameof(OrderAction.Deliver), nameof(OrderAction.Fail)],
        OrderStatus.Failed when o.AttemptCount < DeliveryOrder.MaxDeliveryAttempts => [nameof(OrderAction.Requeue)],
        _ => [],
    };
}
