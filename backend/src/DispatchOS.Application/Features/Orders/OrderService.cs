using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Identity;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Geo;
using DispatchOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Features.Orders;

public sealed class OrderService(
    DispatchDbContext db,
    RequestContext context,
    TransactionRunner tx,
    OrderWorkflow workflow,
    TimeProvider clock)
{
    /// <summary>An active order is at risk if flagged delayed or due within this window.</summary>
    public static readonly TimeSpan AtRiskWindow = TimeSpan.FromMinutes(15);

    public async Task<OrderSummaryDto> CreateAsync(CreateOrderRequest r, CancellationToken ct)
    {
        var reference = r.ReferenceNumber ?? GenerateReference(clock.GetUtcNow());
        return await tx.ExecuteAsync(async c =>
        {
            // Built inside the transaction so a retried attempt re-raises its domain events.
            var now = clock.GetUtcNow();
            var order = DeliveryOrder.Create(
                context.RequiredOrganisationId,
                reference,
                r.CustomerName,
                new Location(r.Pickup.Address, r.Pickup.Latitude, r.Pickup.Longitude, r.Pickup.Zone),
                new Location(r.Dropoff.Address, r.Dropoff.Latitude, r.Dropoff.Longitude, r.Dropoff.Zone),
                r.Priority, r.WeightKg, r.DeliverBy, now, r.ScheduledPickupAt, r.Notes);
            db.Orders.Add(order);
            await db.SaveChangesAsync(c);
            return OrderSummaryDto.From(order);
        }, ct);
    }

    public async Task<OrderSummaryDto> TransitionAsync(Guid orderId, OrderTransitionRequest r, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var order = await workflow.LoadOrderAsync(orderId, c);
            order.EnsureVersion(r.ExpectedVersion);
            await EnsureDriverMayActAsync(order, r.Action, c);
            await workflow.ApplyAsync(order, r.Action, r.Reason, c);
            await db.SaveChangesAsync(c);
            return OrderSummaryDto.From(order);
        }, ct);

    /// <summary>
    /// Users with only the Driver role may progress orders assigned to their own driver profile,
    /// and may not cancel, release or requeue.
    /// </summary>
    private async Task EnsureDriverMayActAsync(DeliveryOrder order, OrderAction action, CancellationToken ct)
    {
        if (context.IsInRole(Roles.Administrator) || context.IsInRole(Roles.Dispatcher) || context.UserId is null) return;
        if (!context.IsInRole(Roles.Driver))
            throw new DomainException("auth.forbidden", "You are not allowed to change orders.", DomainErrorKind.RuleViolation);
        var ownDriverId = await db.Drivers.Where(d => d.UserId == context.UserId).Select(d => (Guid?)d.Id).SingleOrDefaultAsync(ct);
        if (ownDriverId is null || order.AssignedDriverId != ownDriverId)
            throw DomainException.NotFound("order", order.Id); // do not reveal other drivers' orders
        if (action is OrderAction.Cancel or OrderAction.Release or OrderAction.Requeue)
            throw new DomainException("auth.forbidden", "Drivers cannot cancel, release or requeue orders.");
    }

    public async Task<OrderDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, ct)
            ?? throw DomainException.NotFound("order", id);

        var assignments = await (
            from a in db.Assignments.AsNoTracking()
            join d in db.Drivers.AsNoTracking() on a.DriverId equals d.Id
            where a.OrderId == id
            orderby a.AssignedAt
            select new AssignmentHistoryDto(a.Id, a.DriverId, d.CallSign, d.Name, a.AssignmentMethod, a.Status,
                a.AssignedAt, a.ReleasedAt, a.ReleaseReason, a.Score, a.AssignedBy)).ToListAsync(ct);

        var timeline = await db.AuditEvents.AsNoTracking()
            .Where(e => e.AggregateType == "Order" && e.AggregateId == id)
            .OrderBy(e => e.OccurredAt).ThenBy(e => e.Id)
            .Take(500)
            .Select(e => new TimelineEntryDto(e.Id, e.Action, e.PreviousState, e.NewState, e.ActorLabel, e.OccurredAt, e.CorrelationId, e.Data))
            .ToListAsync(ct);

        var now = clock.GetUtcNow();
        DateTimeOffset? simNow = null;
        if (order.SimulationRunId is { } runId)
        {
            var run = await db.SimulationRuns.AsNoTracking().Where(r => r.Id == runId)
                .Select(r => new { r.SimulatedStart, r.Tick }).SingleOrDefaultAsync(ct);
            if (run is not null) simNow = run.SimulatedStart.AddSeconds(run.Tick * Domain.Simulation.SimulationRun.SimulatedSecondsPerTick);
        }
        var legKm = GeoMath.HaversineKm(order.Pickup.Point, order.Dropoff.Point);
        DateTimeOffset? eta = order.Status switch
        {
            OrderStatus.Delivered => order.DeliveredAt,
            OrderStatus.InTransit or OrderStatus.PickedUp => now + TravelEstimator.EstimateTravelTime(legKm),
            _ => null,
        };

        return new OrderDetailDto(OrderSummaryDto.From(order), order.Notes, order.CancellationReason,
            IsAtRisk(order, now, simNow), Math.Round(legKm, 2), eta, OrderWorkflow.AllowedActions(order), assignments, timeline);
    }

    /// <summary>Simulated orders are judged on the simulation clock when it is known.</summary>
    public static bool IsAtRisk(DeliveryOrder o, DateTimeOffset now, DateTimeOffset? simulatedNow = null) =>
        o.IsActive && (o.IsDelayed ||
                       (o.SimulatedDeliverBy is { } sd && simulatedNow is { } sn ? sd - sn : o.DeliverBy - now) <= AtRiskWindow);

    public async Task<PagedResult<OrderSummaryDto>> ListAsync(OrderListQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalise(q.Page, q.PageSize);
        var query = db.Orders.AsNoTracking();

        if (q.Status is { Length: > 0 } statuses) query = query.Where(o => statuses.Contains(o.Status));
        if (q.Priority is { } p) query = query.Where(o => o.Priority == p);
        if (q.DriverId is { } d) query = query.Where(o => o.AssignedDriverId == d);
        if (q.Delayed is { } delayed) query = query.Where(o => o.IsDelayed == delayed);
        if (q.Simulated is { } sim) query = query.Where(o => o.IsSimulated == sim);
        if (q.CreatedFrom is { } from) query = query.Where(o => o.CreatedAt >= from);
        if (q.CreatedTo is { } to) query = query.Where(o => o.CreatedAt < to);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = $"%{EscapeLike(q.Search.Trim())}%";
            query = query.Where(o => EF.Functions.ILike(o.ReferenceNumber, term, "\\") ||
                                     EF.Functions.ILike(o.CustomerName, term, "\\") ||
                                     EF.Functions.ILike(o.Dropoff.Address, term, "\\"));
        }

        query = q.Sort switch
        {
            "createdAt" => query.OrderBy(o => o.CreatedAt).ThenBy(o => o.Id),
            "deliverBy" => query.OrderBy(o => o.DeliverBy).ThenBy(o => o.Id),
            "-deliverBy" => query.OrderByDescending(o => o.DeliverBy).ThenBy(o => o.Id),
            "priority" => query.OrderByDescending(o => o.Priority).ThenBy(o => o.DeliverBy).ThenBy(o => o.Id),
            "reference" => query.OrderBy(o => o.ReferenceNumber),
            "status" => query.OrderBy(o => o.Status).ThenByDescending(o => o.CreatedAt),
            _ => query.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id),
        };

        var total = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<OrderSummaryDto>(items.Select(OrderSummaryDto.From).ToList(), page, size, total);
    }

    private static string GenerateReference(DateTimeOffset now)
    {
        Span<byte> bytes = stackalloc byte[4];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return $"DO-{now:yyMMdd}-{Convert.ToHexString(bytes)}";
    }

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
