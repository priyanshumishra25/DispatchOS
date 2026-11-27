using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Features.Fleet;

public sealed class DriverService(
    DispatchDbContext db,
    RequestContext context,
    TransactionRunner tx,
    OrderWorkflow workflow,
    TimeProvider clock)
{
    public static readonly TimeSpan StaleLocationThreshold = TimeSpan.FromMinutes(2);

    public async Task<PagedResult<DriverSummaryDto>> ListAsync(DriverListQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalise(q.Page, q.PageSize);
        var query = db.Drivers.AsNoTracking();
        if (q.Status is { Length: > 0 } s) query = query.Where(d => s.Contains(d.AvailabilityStatus));
        if (q.Simulated is { } sim) query = query.Where(d => d.IsSimulated == sim);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = $"%{q.Search.Trim().Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(d => EF.Functions.ILike(d.Name, term) || EF.Functions.ILike(d.CallSign, term));
        }
        query = q.Sort switch
        {
            "name" => query.OrderBy(d => d.Name),
            "-workload" => query.OrderByDescending(d => d.ActiveAssignmentCount).ThenBy(d => d.CallSign),
            "status" => query.OrderBy(d => d.AvailabilityStatus).ThenBy(d => d.CallSign),
            _ => query.OrderBy(d => d.CallSign),
        };
        var total = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<DriverSummaryDto>(items.Select(DriverSummaryDto.From).ToList(), page, size, total);
    }

    public async Task<DriverDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var driver = await db.Drivers.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct)
            ?? throw DomainException.NotFound("driver", id);
        var vehicle = driver.AssignedVehicleId is { } vid
            ? await db.Vehicles.AsNoTracking().Where(v => v.Id == vid)
                .Select(v => new VehicleDto(v.Id, v.Registration, v.VehicleType, v.CapacityKg, v.OperationalStatus,
                    driver.Id, driver.CallSign, v.IsSimulated, v.Version)).SingleOrDefaultAsync(ct)
            : null;

        var activeStatuses = new[] { OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit };
        var active = await db.Orders.AsNoTracking()
            .Where(o => o.AssignedDriverId == id && activeStatuses.Contains(o.Status))
            .OrderBy(o => o.AssignedAt).ToListAsync(ct);

        var recent = await (from a in db.Assignments.AsNoTracking()
                            join o in db.Orders.AsNoTracking() on a.OrderId equals o.Id
                            where a.DriverId == id
                            orderby a.AssignedAt descending
                            select new DriverAssignmentHistoryDto(a.Id, a.OrderId, o.ReferenceNumber, a.AssignmentMethod,
                                a.Status, a.AssignedAt, a.ReleasedAt, a.ReleaseReason)).Take(25).ToListAsync(ct);

        var now = clock.GetUtcNow();
        var windowStart = now.AddDays(-30);
        var finished = await (from a in db.Assignments.AsNoTracking()
                              join o in db.Orders.AsNoTracking() on a.OrderId equals o.Id
                              where a.DriverId == id && a.AssignedAt >= windowStart
                              select new { a.Status, o.DeliveredAt, o.DeliverBy, a.AssignedAt }).ToListAsync(ct);
        var delivered = finished.Where(f => f.Status == AssignmentStatus.Completed && f.DeliveredAt != null).ToList();
        var onTime = delivered.Count(f => f.DeliveredAt <= f.DeliverBy);
        var perf = new DriverPerformanceDto(
            delivered.Count,
            finished.Count(f => f.Status == AssignmentStatus.Failed),
            onTime,
            delivered.Count == 0 ? null : Math.Round((double)onTime / delivered.Count, 4),
            delivered.Count == 0 ? null : Math.Round(delivered.Average(f => (f.DeliveredAt!.Value - f.AssignedAt).TotalMinutes), 1),
            finished.Count,
            windowStart);

        var stale = driver.IsOnDuty && (driver.LastLocationUpdate is null || now - driver.LastLocationUpdate > StaleLocationThreshold);
        return new DriverDetailDto(DriverSummaryDto.From(driver), vehicle, active.Select(OrderSummaryDto.From).ToList(),
            recent, perf, stale);
    }

    public async Task<DriverSummaryDto> CreateAsync(CreateDriverRequest r, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var driver = Driver.Create(context.RequiredOrganisationId, r.Name, r.CallSign, r.MaximumCapacity,
                clock.GetUtcNow(), r.UserId);
            if (r.VehicleId is { } vid)
            {
                var vehicle = await db.Vehicles.SingleOrDefaultAsync(v => v.Id == vid, c)
                    ?? throw DomainException.NotFound("vehicle", vid);
                driver.AssignVehicle(vehicle);
            }
            db.Drivers.Add(driver);
            await db.SaveChangesAsync(c);
            return DriverSummaryDto.From(driver);
        }, ct);

    public async Task<DriverSummaryDto> UpdateAsync(Guid id, UpdateDriverRequest r, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var driver = await workflow.LockDriverAsync(id, c);
            driver.EnsureVersion(r.ExpectedVersion);
            driver.UpdateProfile(r.Name, r.MaximumCapacity);
            await db.SaveChangesAsync(c);
            return DriverSummaryDto.From(driver);
        }, ct);

    public async Task<DriverSummaryDto> AssignVehicleAsync(Guid id, AssignVehicleRequest r, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var driver = await workflow.LockDriverAsync(id, c);
            driver.EnsureVersion(r.ExpectedVersion);
            Vehicle? vehicle = null;
            if (r.VehicleId is { } vid)
                vehicle = await db.Vehicles.SingleOrDefaultAsync(v => v.Id == vid, c) ?? throw DomainException.NotFound("vehicle", vid);
            if (vehicle is { OperationalStatus: VehicleStatus.Retired })
                throw new DomainException("vehicle.retired", "A retired vehicle cannot be assigned.");
            driver.AssignVehicle(vehicle);
            await db.SaveChangesAsync(c);
            return DriverSummaryDto.From(driver);
        }, ct);

    /// <summary>
    /// Changes a driver's duty status. Marking a driver unavailable releases any work not yet picked
    /// up back to the queue (for reassignment). Loaded parcels block the change unless
    /// <see cref="SetDutyStatusRequest.FailLoadedOrders"/> is set, in which case they are failed
    /// with the given reason (e.g. vehicle breakdown) so they can be re-queued.
    /// </summary>
    public async Task<DriverSummaryDto> SetDutyStatusAsync(Guid id, SetDutyStatusRequest r, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var driver = await workflow.LockDriverAsync(id, c);
            driver.EnsureVersion(r.ExpectedVersion);
            var now = clock.GetUtcNow();
            switch (r.Status)
            {
                case DutyStatus.OnDuty:
                    driver.GoOnDuty(now);
                    break;
                case DutyStatus.Offline:
                    driver.GoOffline(now);
                    break;
                case DutyStatus.Unavailable:
                    await ResolveActiveWorkAsync(driver, r.Reason!, r.FailLoadedOrders, c);
                    driver.MarkUnavailable(r.Reason!, now);
                    break;
            }
            await db.SaveChangesAsync(c);
            return DriverSummaryDto.From(driver);
        }, ct);

    private async Task ResolveActiveWorkAsync(Driver driver, string reason, bool failLoaded, CancellationToken ct)
    {
        var holding = new[] { OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit };
        var orders = await db.Orders.Where(o => o.AssignedDriverId == driver.Id && holding.Contains(o.Status))
            .OrderBy(o => o.Id).ToListAsync(ct);
        if (!failLoaded && orders.Any(o => OrderStateMachine.IsLoaded(o.Status)))
            throw DomainException.Conflict("driver.has_loaded_orders",
                $"Driver {driver.CallSign} is carrying parcels. Deliver or fail them first, or set failLoadedOrders.");
        foreach (var order in orders)
        {
            var action = OrderStateMachine.IsLoaded(order.Status) ? OrderAction.Fail : OrderAction.Release;
            await workflow.ApplyAsync(order, action, $"Driver unavailable: {reason}", ct);
        }
    }
}
