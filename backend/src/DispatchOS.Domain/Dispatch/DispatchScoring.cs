using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Geo;
using DispatchOS.Domain.Orders;

namespace DispatchOS.Domain.Dispatch;

public enum DispatchStrategyKind
{
    /// <summary>Weighted multi-factor score (default).</summary>
    Weighted,
    /// <summary>Baseline: closest eligible driver by straight-line distance.</summary>
    NearestAvailable,
    /// <summary>Baseline: eligible driver with the lowest workload ratio, distance as tie-break.</summary>
    LeastLoaded,
}

/// <summary>What the scorer needs to know about an order.</summary>
public sealed record DispatchOrder(
    Guid OrderId, string ReferenceNumber, GeoPoint Pickup, GeoPoint Dropoff,
    OrderPriority Priority, decimal WeightKg, DateTimeOffset DeliverBy);

/// <summary>What the scorer needs to know about a driver and their vehicle.</summary>
public sealed record DispatchCandidate(
    Guid DriverId, string CallSign, GeoPoint? Location, DriverAvailability Availability,
    int ActiveAssignments, int MaximumCapacity,
    VehicleType? VehicleType, decimal? VehicleCapacityKg, bool VehicleOperational,
    GeoPoint? ProjectedLocation = null)
{
    /// <summary>Where the driver will be when their queued work is done (last queued drop-off), else where they are.</summary>
    public GeoPoint? PositionWhenFree => ProjectedLocation ?? Location;
}

public sealed record ScoreFactors(
    double DistanceScore, double WorkloadScore, double AvailabilityScore,
    double VehicleSuitabilityScore, double EtaScore);

public sealed record ScoreWeights(double Distance, double Workload, double Availability, double VehicleSuitability, double Eta)
{
    public static readonly ScoreWeights Default = new(0.35, 0.20, 0.10, 0.15, 0.20);

    /// <summary>Urgent and high-priority work leans harder on proximity and deadline.</summary>
    public static ScoreWeights ForPriority(OrderPriority priority) => priority switch
    {
        OrderPriority.Urgent => new(0.45, 0.10, 0.05, 0.10, 0.30),
        OrderPriority.High => new(0.40, 0.15, 0.08, 0.12, 0.25),
        OrderPriority.Low => new(0.25, 0.30, 0.10, 0.20, 0.15),
        _ => Default,
    };

    public double Sum => Distance + Workload + Availability + VehicleSuitability + Eta;
}

public sealed record ScoredCandidate(
    Guid DriverId, string CallSign, double Score, ScoreFactors Factors,
    double PickupDistanceKm, TimeSpan EstimatedPickupTime, DateTimeOffset ProjectedDeliveryAt);

public sealed record ExcludedCandidate(Guid DriverId, string CallSign, string Reason);

public sealed record DispatchDecision(
    DispatchOrder Order,
    DispatchStrategyKind Strategy,
    ScoreWeights Weights,
    ScoredCandidate? Selected,
    IReadOnlyList<ScoredCandidate> Ranked,
    IReadOnlyList<ExcludedCandidate> Excluded)
{
    public static readonly IReadOnlyList<string> Assumptions =
    [
        "Distances are straight-line (Haversine) kilometres, not road distances.",
        $"Travel time assumes road distance ≈ {TravelEstimator.RoadDetourFactor}× straight-line at {TravelEstimator.AverageUrbanSpeedKmh} km/h.",
        $"Each order already held by a driver adds {DispatchScorer.QueuePenaltyMinutes} minutes before they reach a new pickup.",
        "Weighted strategy: for drivers with queued work, distance is measured from the drop-off of their last queued order (where they will be when free). Baselines use the current position.",
        "Drivers without a known location receive a distance score of 0.",
    ];
}

/// <summary>
/// Deterministic, explainable driver scoring. Every factor is normalised to [0, 1] and combined
/// with priority-dependent weights. Ties break on distance, then call sign (ordinal), so the
/// same inputs always yield the same choice.
/// </summary>
public static class DispatchScorer
{
    public const double DistanceDecayKm = 3.0;
    public const int QueuePenaltyMinutes = 12;

    public static DispatchDecision Decide(
        DispatchOrder order, IEnumerable<DispatchCandidate> candidates, DateTimeOffset now,
        DispatchStrategyKind strategy = DispatchStrategyKind.Weighted)
    {
        var weights = ScoreWeights.ForPriority(order.Priority);
        var ranked = new List<ScoredCandidate>();
        var excluded = new List<ExcludedCandidate>();

        foreach (var c in candidates)
        {
            var reason = Ineligibility(order, c);
            if (reason is not null)
            {
                excluded.Add(new ExcludedCandidate(c.DriverId, c.CallSign, reason));
                continue;
            }
            ranked.Add(Score(order, c, weights, now, useProjected: strategy == DispatchStrategyKind.Weighted));
        }

        IOrderedEnumerable<ScoredCandidate> ordered = strategy switch
        {
            DispatchStrategyKind.NearestAvailable => ranked.OrderBy(r => r.PickupDistanceKm),
            DispatchStrategyKind.LeastLoaded => ranked.OrderByDescending(r => r.Factors.WorkloadScore).ThenBy(r => r.PickupDistanceKm),
            _ => ranked.OrderByDescending(r => r.Score).ThenBy(r => r.PickupDistanceKm),
        };
        var result = ordered.ThenBy(r => r.CallSign, StringComparer.Ordinal).ToList();
        excluded.Sort((a, b) => string.CompareOrdinal(a.CallSign, b.CallSign));

        return new DispatchDecision(order, strategy, weights, result.FirstOrDefault(), result, excluded);
    }

    /// <summary>Returns null when eligible, otherwise a human-readable reason.</summary>
    public static string? Ineligibility(DispatchOrder order, DispatchCandidate c)
    {
        if (c.Availability is DriverAvailability.Offline or DriverAvailability.Unavailable)
            return $"Driver is {c.Availability}.";
        if (c.ActiveAssignments >= c.MaximumCapacity)
            return $"At capacity ({c.ActiveAssignments}/{c.MaximumCapacity}).";
        if (c.VehicleType is null || c.VehicleCapacityKg is null)
            return "No vehicle assigned.";
        if (!c.VehicleOperational)
            return "Vehicle is not operational.";
        if (order.WeightKg > c.VehicleCapacityKg)
            return $"Vehicle payload {c.VehicleCapacityKg} kg is below order weight {order.WeightKg} kg.";
        return null;
    }

    public static ScoredCandidate Score(DispatchOrder order, DispatchCandidate c, ScoreWeights w, DateTimeOffset now, bool useProjected = true)
    {
        var origin = useProjected ? c.PositionWhenFree : c.Location;
        var distanceKm = origin is { } loc ? GeoMath.HaversineKm(loc, order.Pickup) : double.PositiveInfinity;
        var distanceScore = double.IsPositiveInfinity(distanceKm) ? 0 : Math.Exp(-distanceKm / DistanceDecayKm);

        var workloadScore = c.MaximumCapacity == 0 ? 0 : 1.0 - (double)c.ActiveAssignments / c.MaximumCapacity;

        var availabilityScore = c.Availability switch
        {
            DriverAvailability.Available => 1.0,
            DriverAvailability.Assigned => 0.7,
            DriverAvailability.OnDelivery => 0.5,
            _ => 0.0,
        };

        var vehicleScore = VehicleSuitability(order.WeightKg, c.VehicleType!.Value);

        var toPickup = double.IsPositiveInfinity(distanceKm)
            ? TimeSpan.FromMinutes(60)
            : TravelEstimator.EstimateTravelTime(distanceKm);
        var queue = TimeSpan.FromMinutes(QueuePenaltyMinutes * c.ActiveAssignments);
        var leg = TravelEstimator.EstimateTravelTime(GeoMath.HaversineKm(order.Pickup, order.Dropoff));
        var projected = now + queue + toPickup + leg;
        var slackMinutes = (order.DeliverBy - projected).TotalMinutes;
        var etaScore = Math.Clamp((slackMinutes + 30) / 60.0, 0, 1); // −30 min → 0, +30 min → 1

        var factors = new ScoreFactors(Round(distanceScore), Round(workloadScore), Round(availabilityScore),
            Round(vehicleScore), Round(etaScore));
        var score = (w.Distance * distanceScore + w.Workload * workloadScore + w.Availability * availabilityScore +
                     w.VehicleSuitability * vehicleScore + w.Eta * etaScore) / w.Sum;

        return new ScoredCandidate(c.DriverId, c.CallSign, Round(score), factors,
            Math.Round(distanceKm, 3), toPickup + queue, projected);
    }

    /// <summary>
    /// Prefers the smallest vehicle class that can carry the load, so a 2 kg parcel does not tie
    /// up a truck. Each class above the ideal costs 0.25.
    /// </summary>
    public static double VehicleSuitability(decimal weightKg, VehicleType type)
    {
        var ideal = weightKg switch
        {
            <= 10m => VehicleType.Bicycle,
            <= 25m => VehicleType.Motorcycle,
            <= 120m => VehicleType.Car,
            <= 800m => VehicleType.Van,
            _ => VehicleType.Truck,
        };
        var gap = (int)type - (int)ideal;
        return gap < 0 ? 0.5 : Math.Max(0, 1 - 0.25 * gap);
    }

    private static double Round(double v) => Math.Round(v, 4);
}

/// <summary>
/// Greedy batch planner: orders are considered by priority (desc), deadline (asc) and reference
/// number, each taking the best remaining candidate. Candidate workload is updated as the plan
/// grows so one driver is never over-committed within a batch. The plan is advisory; each
/// assignment is still validated and applied transactionally.
/// </summary>
public static class BatchDispatchPlanner
{
    public sealed record PlannedAssignment(DispatchDecision Decision, Guid DriverId);

    public static IReadOnlyList<PlannedAssignment> Plan(
        IEnumerable<DispatchOrder> pendingOrders, IEnumerable<DispatchCandidate> candidates,
        DateTimeOffset now, DispatchStrategyKind strategy, int maxAssignments = int.MaxValue)
    {
        var pool = candidates.ToDictionary(c => c.DriverId);
        var plan = new List<PlannedAssignment>();
        var ordered = pendingOrders
            .OrderByDescending(o => o.Priority)
            .ThenBy(o => o.DeliverBy)
            .ThenBy(o => o.ReferenceNumber, StringComparer.Ordinal);

        foreach (var order in ordered)
        {
            if (plan.Count >= maxAssignments) break;
            var decision = DispatchScorer.Decide(order, pool.Values, now, strategy);
            if (decision.Selected is not { } chosen) continue;
            plan.Add(new PlannedAssignment(decision, chosen.DriverId));
            var c = pool[chosen.DriverId];
            pool[chosen.DriverId] = c with
            {
                ActiveAssignments = c.ActiveAssignments + 1,
                ProjectedLocation = order.Dropoff,
                Availability = c.Availability == DriverAvailability.Available ? DriverAvailability.Assigned : c.Availability,
            };
        }
        return plan;
    }
}
