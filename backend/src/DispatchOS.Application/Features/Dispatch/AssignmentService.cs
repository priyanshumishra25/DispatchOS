using System.Diagnostics;
using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Geo;
using DispatchOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DispatchOS.Application.Features.Dispatch;

/// <summary>Manual and automatic assignment. Every mutation runs in its own transaction.</summary>
public sealed class AssignmentService(
    DispatchDbContext db,
    TransactionRunner tx,
    OrderWorkflow workflow,
    TimeProvider clock,
    ILogger<AssignmentService> logger)
{
    public async Task<AssignmentResultDto> AssignAsync(AssignOrderRequest r, AssignmentMethod method, CancellationToken ct)
    {
        try
        {
            return await tx.ExecuteAsync(async c =>
            {
                var order = await workflow.LoadOrderAsync(r.OrderId, c);
                order.EnsureVersion(r.ExpectedVersion);
                var assignment = await workflow.AssignAsync(order, r.DriverId, method, null, null, c);
                await db.SaveChangesAsync(c);
                DispatchMetrics.AssignmentsCreated.Add(1, new KeyValuePair<string, object?>("method", method.ToString()));
                return await ResultAsync(assignment, order, null, c);
            }, ct);
        }
        catch (Exception ex) when (IsConflict(ex))
        {
            DispatchMetrics.AssignmentConflicts.Add(1, new KeyValuePair<string, object?>("method", method.ToString()));
            throw;
        }
    }

    /// <summary>Atomically releases the current driver and assigns another (before pickup only).</summary>
    public async Task<AssignmentResultDto> ReassignAsync(Guid orderId, ReassignOrderRequest r, CancellationToken ct)
    {
        try
        {
            return await tx.ExecuteAsync(async c =>
            {
                var order = await workflow.LoadOrderAsync(orderId, c);
                order.EnsureVersion(r.ExpectedVersion);
                if (!OrderStateMachine.IsReassignable(order.Status))
                    throw DomainException.Conflict("order.not_reassignable",
                        $"Order {order.ReferenceNumber} is {order.Status}; only orders not yet picked up can be reassigned.");
                if (order.AssignedDriverId == r.DriverId)
                    throw new DomainException("order.same_driver", "The order is already assigned to this driver.");

                // Lock both drivers in id order to keep lock acquisition deterministic.
                foreach (var id in new[] { order.AssignedDriverId!.Value, r.DriverId }.Order())
                    await workflow.LockDriverAsync(id, c);

                await workflow.ApplyAsync(order, OrderAction.Release, r.Reason ?? "Reassigned by dispatcher", c);
                var assignment = await workflow.AssignAsync(order, r.DriverId, AssignmentMethod.Manual, null, null, c);
                await db.SaveChangesAsync(c);
                return await ResultAsync(assignment, order, null, c);
            }, ct);
        }
        catch (Exception ex) when (IsConflict(ex))
        {
            DispatchMetrics.AssignmentConflicts.Add(1, new KeyValuePair<string, object?>("method", "Reassign"));
            throw;
        }
    }

    public async Task<DispatchRecommendationDto> RecommendAsync(Guid orderId, DispatchStrategyKind strategy, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId, ct)
            ?? throw DomainException.NotFound("order", orderId);
        var candidates = await LoadCandidatesAsync(ct);
        var sw = Stopwatch.StartNew();
        var decision = DispatchScorer.Decide(ToDispatchOrder(order), candidates, clock.GetUtcNow(), strategy);
        sw.Stop();
        DispatchMetrics.DispatchDecisionDuration.Record(sw.Elapsed.TotalMilliseconds);
        return DispatchRecommendationDto.From(decision, sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>
    /// Scores all candidates and assigns the best one. If the chosen driver is taken by a concurrent
    /// transaction, falls back to the next-ranked candidate (up to three attempts).
    /// </summary>
    public async Task<AssignmentResultDto> AutoAssignAsync(AutoAssignRequest r, AssignmentMethod method, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == r.OrderId, ct)
            ?? throw DomainException.NotFound("order", r.OrderId);
        order.EnsureVersion(r.ExpectedVersion);
        var decision = DispatchScorer.Decide(ToDispatchOrder(order), await LoadCandidatesAsync(ct), clock.GetUtcNow(), r.Strategy);
        if (decision.Selected is null)
            throw DomainException.Conflict("dispatch.no_eligible_driver",
                $"No eligible driver for order {order.ReferenceNumber}. {decision.Excluded.Count} driver(s) excluded.");

        DomainException? last = null;
        foreach (var candidate in decision.Ranked.Take(3))
        {
            try
            {
                return await ApplyScoredAsync(order.Id, order.Version, candidate, decision, method, ct);
            }
            catch (DomainException ex) when (ex.Code is "driver.capacity_exceeded" or "driver.not_available")
            {
                DispatchMetrics.AssignmentConflicts.Add(1, new KeyValuePair<string, object?>("method", method.ToString()));
                logger.LogInformation("Candidate {CallSign} no longer eligible for {Order}: {Code}; trying next",
                    candidate.CallSign, order.ReferenceNumber, ex.Code);
                last = ex;
                db.ChangeTracker.Clear();
            }
        }
        throw last!;
    }

    /// <summary>Plans assignments for pending orders and applies each in its own transaction.</summary>
    public async Task<AutoDispatchBatchResult> AutoDispatchPendingAsync(AutoDispatchBatchRequest r, AssignmentMethod method,
        Func<DeliveryOrder, bool>? filter, CancellationToken ct)
    {
        var pending = await db.Orders.AsNoTracking().Where(o => o.Status == OrderStatus.Pending)
            .OrderByDescending(o => o.Priority).ThenBy(o => o.DeliverBy).Take(500).ToListAsync(ct);
        if (filter is not null) pending = pending.Where(filter).ToList();
        var byId = pending.ToDictionary(o => o.Id);
        var plan = BatchDispatchPlanner.Plan(pending.Select(ToDispatchOrder), await LoadCandidatesAsync(ct),
            clock.GetUtcNow(), r.Strategy, r.MaxAssignments);

        var results = new List<AssignmentResultDto>();
        var conflicts = 0;
        foreach (var p in plan)
        {
            var order = byId[p.Decision.Order.OrderId];
            try
            {
                results.Add(await ApplyScoredAsync(order.Id, order.Version, p.Decision.Selected!, p.Decision, method, ct));
            }
            catch (Exception ex) when (IsConflict(ex))
            {
                conflicts++;
                DispatchMetrics.AssignmentConflicts.Add(1, new KeyValuePair<string, object?>("method", method.ToString()));
                db.ChangeTracker.Clear();
            }
        }
        return new AutoDispatchBatchResult(pending.Count, results.Count, conflicts, pending.Count - plan.Count, results);
    }

    internal async Task<AssignmentResultDto> ApplyScoredAsync(Guid orderId, int expectedVersion, ScoredCandidate candidate,
        DispatchDecision decision, AssignmentMethod method, CancellationToken ct)
    {
        var explanation = DispatchJson.Serialize(new
        {
            strategy = decision.Strategy,
            weights = decision.Weights,
            selected = DispatchRecommendationDto.ToDto(candidate),
            runnersUp = decision.Ranked.Where(x => x.DriverId != candidate.DriverId).Take(3).Select(DispatchRecommendationDto.ToDto),
            excludedCount = decision.Excluded.Count,
            assumptions = DispatchDecision.Assumptions,
        });
        return await tx.ExecuteAsync(async c =>
        {
            var order = await workflow.LoadOrderAsync(orderId, c);
            order.EnsureVersion(expectedVersion);
            var assignment = await workflow.AssignAsync(order, candidate.DriverId, method, candidate.Score, explanation, c);
            await db.SaveChangesAsync(c);
            DispatchMetrics.AssignmentsCreated.Add(1, new KeyValuePair<string, object?>("method", method.ToString()));
            return await ResultAsync(assignment, order, DispatchRecommendationDto.ToDto(candidate), c);
        }, ct);
    }

    public async Task<List<DispatchCandidate>> LoadCandidatesAsync(CancellationToken ct)
    {
        var candidates = await LoadBaseCandidatesAsync(ct);
        // Projected position: drop-off of each driver's most recently assigned active order.
        var holding = new[] { OrderStatus.Assigned, OrderStatus.EnRouteToPickup, OrderStatus.PickedUp, OrderStatus.InTransit };
        var queued = await db.Orders.AsNoTracking().Where(o => o.AssignedDriverId != null && holding.Contains(o.Status))
            .Select(o => new { DriverId = o.AssignedDriverId!.Value, o.AssignedAt, o.Dropoff.Latitude, o.Dropoff.Longitude }).ToListAsync(ct);
        var last = queued.GroupBy(q => q.DriverId).ToDictionary(g => g.Key, g => g.MaxBy(q => q.AssignedAt)!);
        return candidates.Select(c => last.TryGetValue(c.DriverId, out var q) ? c with { ProjectedLocation = new GeoPoint(q.Latitude, q.Longitude) } : c).ToList();
    }

    private async Task<List<DispatchCandidate>> LoadBaseCandidatesAsync(CancellationToken ct) =>
        await (from d in db.Drivers.AsNoTracking()
               join v in db.Vehicles.AsNoTracking() on d.AssignedVehicleId equals v.Id into vj
               from v in vj.DefaultIfEmpty()
               where d.AvailabilityStatus != DriverAvailability.Offline
               orderby d.CallSign
               select new DispatchCandidate(
                   d.Id, d.CallSign,
                   d.LastKnownLatitude != null && d.LastKnownLongitude != null
                       ? new GeoPoint(d.LastKnownLatitude.Value, d.LastKnownLongitude.Value) : null,
                   d.AvailabilityStatus, d.ActiveAssignmentCount, d.MaximumCapacity,
                   v == null ? null : v.VehicleType, v == null ? null : v.CapacityKg,
                   v != null && v.OperationalStatus == VehicleStatus.Active)).ToListAsync(ct);

    public static DispatchOrder ToDispatchOrder(DeliveryOrder o) =>
        new(o.Id, o.ReferenceNumber, o.Pickup.Point, o.Dropoff.Point, o.Priority, o.WeightKg, o.DeliverBy);

    private async Task<AssignmentResultDto> ResultAsync(Assignment a, DeliveryOrder order, CandidateScoreDto? score, CancellationToken ct)
    {
        var driver = await db.Drivers.AsNoTracking().SingleAsync(d => d.Id == a.DriverId, ct);
        return new AssignmentResultDto(a.Id, OrderSummaryDto.From(order), DriverSummaryDto.From(driver), score);
    }

    private static bool IsConflict(Exception ex) =>
        ex is DomainException { Kind: DomainErrorKind.Conflict } || DatabaseErrors.Translate(ex) is not null;
}
