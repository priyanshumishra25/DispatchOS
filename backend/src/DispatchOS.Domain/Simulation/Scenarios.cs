using DispatchOS.Domain.Orders;

namespace DispatchOS.Domain.Simulation;

/// <summary>Tunable parameters of a scenario. Probabilities are per tick unless stated.</summary>
public sealed record ScenarioDefinition
{
    public required ScenarioKind Kind { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Demonstrates { get; init; }
    public int DriverCount { get; init; } = 50;
    public double OnDutyFraction { get; init; } = 0.9;
    public int InitialOrders { get; init; } = 150;
    /// <summary>Mean new orders per tick (Poisson) outside surges. 0.42/tick ≈ 76 orders per simulated hour.</summary>
    public double ArrivalRate { get; init; } = 0.42;
    public double SurgeArrivalRate { get; init; } = 0;
    public long SurgeStartTick { get; init; }
    public long SurgeEndTick { get; init; }
    public double DelayProbability { get; init; } = 0.003;
    public double FailureProbability { get; init; } = 0.04;
    public double UnavailabilityProbability { get; init; } = 0.0006;
    public long BreakdownTick { get; init; } = -1;
    public int BreakdownCount { get; init; }
    /// <summary>Every N ticks, inject a burst of urgent CBD orders (0 = never).</summary>
    public int UrgentBurstEvery { get; init; }
    public int UrgentBurstSize { get; init; }
    /// <summary>Concurrent competing assignment attempts per contended order (0 = no contention).</summary>
    public int ContendingDispatchers { get; init; }
    public int ContendedOrdersPerTick { get; init; }
    public IReadOnlyList<(OrderPriority Item, double Weight)> PriorityMix { get; init; } =
        [(OrderPriority.Low, 0.15), (OrderPriority.Normal, 0.60), (OrderPriority.High, 0.20), (OrderPriority.Urgent, 0.05)];

    /// <summary>Straight-line driver speed. 20.7 km/h ≈ 28 km/h road speed ÷ 1.35 detour factor.</summary>
    public double DriverSpeedKmh { get; init; } = Geo.TravelEstimator.AverageUrbanSpeedKmh / Geo.TravelEstimator.RoadDetourFactor;

    public double ArrivalRateAt(long tick) =>
        SurgeArrivalRate > 0 && tick >= SurgeStartTick && tick < SurgeEndTick ? SurgeArrivalRate : ArrivalRate;
}

public static class ScenarioCatalog
{
    public static readonly IReadOnlyList<ScenarioDefinition> All =
    [
        new()
        {
            Kind = ScenarioKind.NormalOperations,
            Name = "Normal Operations",
            Description = "A typical weekday: 50 drivers, a 150-order opening backlog, steady arrivals, occasional delays and failures.",
            Demonstrates = "Automatic dispatch, live movement, lifecycle transitions, on-time tracking.",
        },
        new()
        {
            Kind = ScenarioKind.PeakHourSurge,
            Name = "Peak-Hour Surge",
            Description = "Arrivals more than triple for one simulated hour; every driver is on shift.",
            Demonstrates = "Queue growth, capacity saturation, at-risk detection and recovery after the surge.",
            OnDutyFraction = 1.0,
            InitialOrders = 120,
            SurgeArrivalRate = 1.8,
            SurgeStartTick = 60,
            SurgeEndTick = 240,
        },
        new()
        {
            Kind = ScenarioKind.DriverShortage,
            Name = "Driver Shortage",
            Description = "Only 40% of drivers are on shift and breaks are more frequent.",
            Demonstrates = "Prioritisation under scarcity: urgent work is served first, low priority waits and goes late.",
            OnDutyFraction = 0.4,
            UnavailabilityProbability = 0.002,
        },
        new()
        {
            Kind = ScenarioKind.HighPriorityDelivery,
            Name = "High-Priority Delivery",
            Description = "Bursts of urgent orders appear in the CBD every few simulated minutes.",
            Demonstrates = "Priority-weighted scoring: urgent orders take the closest capable drivers ahead of the backlog.",
            UrgentBurstEvery = 25,
            UrgentBurstSize = 3,
        },
        new()
        {
            Kind = ScenarioKind.VehicleBreakdown,
            Name = "Vehicle Breakdown",
            Description = "Several loaded vehicles break down; their parcels fail, are re-queued and reassigned.",
            Demonstrates = "Failure handling, re-queueing with attempt limits, reassignment and critical alerts.",
            BreakdownTick = 40,
            BreakdownCount = 3,
        },
        new()
        {
            Kind = ScenarioKind.DispatchContention,
            Name = "Dispatch Contention",
            Description = "Several virtual dispatchers race to assign the same orders at the same moment.",
            Demonstrates = "Concurrency control: exactly one assignment wins; the rest receive 409 Conflict and are counted.",
            ContendingDispatchers = 4,
            ContendedOrdersPerTick = 2,
        },
    ];

    public static ScenarioDefinition Get(ScenarioKind kind) => All.First(s => s.Kind == kind);

    /// <summary>Delivery deadline (simulated minutes) by priority.</summary>
    public static int SlaMinutes(OrderPriority p) => p switch
    {
        OrderPriority.Urgent => 40,
        OrderPriority.High => 75,
        OrderPriority.Normal => 150,
        _ => 300,
    };
}
