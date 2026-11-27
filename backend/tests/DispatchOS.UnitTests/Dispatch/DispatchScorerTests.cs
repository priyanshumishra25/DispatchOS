using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Geo;
using DispatchOS.Domain.Orders;

namespace DispatchOS.UnitTests.Dispatch;

public class DispatchScorerTests
{
    private static readonly GeoPoint Pickup = new(-33.8735, 151.2070);
    private static readonly GeoPoint Dropoff = new(-33.8860, 151.2110);

    private static DispatchOrder Order(OrderPriority p = OrderPriority.Normal, decimal kg = 2, int dueMinutes = 120) =>
        new(Guid.NewGuid(), "R-1", Pickup, Dropoff, p, kg, TestData.Now.AddMinutes(dueMinutes));

    private static DispatchCandidate Candidate(string callSign, double kmNorth, int active = 0, int capacity = 3,
        DriverAvailability status = DriverAvailability.Available, VehicleType type = VehicleType.Car, bool operational = true) =>
        new(Guid.NewGuid(), callSign, new GeoPoint(Pickup.Latitude + kmNorth / 111.32, Pickup.Longitude), status, active, capacity,
            type, Vehicle.DefaultCapacityKg(type), operational);

    [Fact]
    public void Excludes_ineligible_drivers_with_reasons()
    {
        var decision = DispatchScorer.Decide(Order(kg: 500), [
            Candidate("A", 1, status: DriverAvailability.Offline),
            Candidate("B", 1, active: 3, capacity: 3),
            Candidate("C", 1, operational: false),
            Candidate("D", 1, type: VehicleType.Car), // 150 kg payload < 500 kg
            new DispatchCandidate(Guid.NewGuid(), "E", Pickup, DriverAvailability.Available, 0, 2, null, null, false),
        ], TestData.Now);

        Assert.Null(decision.Selected);
        Assert.Equal(["A", "B", "C", "D", "E"], decision.Excluded.Select(e => e.CallSign));
        Assert.Contains("Offline", decision.Excluded[0].Reason);
        Assert.Contains("capacity", decision.Excluded[1].Reason);
        Assert.Contains("not operational", decision.Excluded[2].Reason);
        Assert.Contains("payload", decision.Excluded[3].Reason);
        Assert.Contains("No vehicle", decision.Excluded[4].Reason);
    }

    [Fact]
    public void Prefers_the_closer_driver_when_everything_else_is_equal()
    {
        var decision = DispatchScorer.Decide(Order(), [Candidate("FAR", 8), Candidate("NEAR", 1)], TestData.Now);
        Assert.Equal("NEAR", decision.Selected!.CallSign);
        Assert.True(decision.Ranked[0].Factors.DistanceScore > decision.Ranked[1].Factors.DistanceScore);
    }

    [Fact]
    public void Workload_can_outweigh_small_distance_differences()
    {
        var busy = Candidate("BUSY", 1.0, active: 2, capacity: 3, status: DriverAvailability.Assigned);
        var idle = Candidate("IDLE", 1.5);
        Assert.Equal("IDLE", DispatchScorer.Decide(Order(), [busy, idle], TestData.Now).Selected!.CallSign);
    }

    [Fact]
    public void Urgent_orders_weight_distance_more_heavily()
    {
        Assert.True(ScoreWeights.ForPriority(OrderPriority.Urgent).Distance > ScoreWeights.ForPriority(OrderPriority.Normal).Distance);
        Assert.True(ScoreWeights.ForPriority(OrderPriority.Urgent).Eta > ScoreWeights.ForPriority(OrderPriority.Low).Eta);
    }

    [Fact]
    public void Scores_and_factors_are_normalised()
    {
        var d = DispatchScorer.Decide(Order(), [Candidate("A", 0.5), Candidate("B", 4, active: 1), Candidate("C", 20)], TestData.Now);
        foreach (var c in d.Ranked)
        {
            Assert.InRange(c.Score, 0, 1);
            foreach (var f in new[] { c.Factors.DistanceScore, c.Factors.WorkloadScore, c.Factors.AvailabilityScore, c.Factors.EtaScore, c.Factors.VehicleSuitabilityScore })
                Assert.InRange(f, 0, 1);
        }
    }

    [Fact]
    public void Ties_break_deterministically_by_call_sign()
    {
        var a = Candidate("SYD-02", 2);
        var b = Candidate("SYD-01", 2);
        Assert.Equal("SYD-01", DispatchScorer.Decide(Order(), [a, b], TestData.Now).Selected!.CallSign);
        Assert.Equal("SYD-01", DispatchScorer.Decide(Order(), [b, a], TestData.Now).Selected!.CallSign);
    }

    [Theory]
    [InlineData(2, VehicleType.Bicycle, 1.0)]
    [InlineData(2, VehicleType.Truck, 0.0)]
    [InlineData(50, VehicleType.Car, 1.0)]
    [InlineData(50, VehicleType.Van, 0.75)]
    public void Vehicle_suitability_prefers_the_smallest_capable_class(decimal kg, VehicleType type, double expected) =>
        Assert.Equal(expected, DispatchScorer.VehicleSuitability(kg, type));

    [Fact]
    public void Nearest_baseline_ignores_workload()
    {
        var busyNear = Candidate("BUSY", 0.5, active: 2, capacity: 3, status: DriverAvailability.Assigned);
        var idleFar = Candidate("IDLE", 3);
        Assert.Equal("BUSY", DispatchScorer.Decide(Order(), [busyNear, idleFar], TestData.Now, DispatchStrategyKind.NearestAvailable).Selected!.CallSign);
    }

    [Fact]
    public void Batch_planner_never_over_commits_a_driver()
    {
        var only = Candidate("ONLY", 1, capacity: 2);
        var orders = Enumerable.Range(0, 5).Select(i => Order() with { ReferenceNumber = $"R-{i}" }).ToList();
        var plan = BatchDispatchPlanner.Plan(orders, [only], TestData.Now, DispatchStrategyKind.Weighted);
        Assert.Equal(2, plan.Count);
    }

    [Fact]
    public void Batch_planner_serves_urgent_orders_first()
    {
        var orders = new[]
        {
            Order(OrderPriority.Low) with { ReferenceNumber = "LOW" },
            Order(OrderPriority.Urgent) with { ReferenceNumber = "URGENT" },
            Order(OrderPriority.Normal) with { ReferenceNumber = "NORMAL" },
        };
        var plan = BatchDispatchPlanner.Plan(orders, [Candidate("ONLY", 1, capacity: 1)], TestData.Now, DispatchStrategyKind.Weighted);
        Assert.Equal("URGENT", Assert.Single(plan).Decision.Order.ReferenceNumber);
    }
}

public class GeoMathTests
{
    [Fact]
    public void Haversine_matches_known_distance_cbd_to_parramatta()
    {
        // Sydney Town Hall (-33.8732, 151.2061) to Parramatta (-33.8150, 151.0011) ≈ 20 km great-circle.
        var km = GeoMath.HaversineKm(new GeoPoint(-33.8732, 151.2061), new GeoPoint(-33.8150, 151.0011));
        Assert.InRange(km, 19.5, 20.5);
    }

    [Fact]
    public void StepTowards_never_overshoots()
    {
        var a = new GeoPoint(-33.87, 151.20);
        var b = new GeoPoint(-33.88, 151.21);
        var half = GeoMath.StepTowards(a, b, GeoMath.HaversineKm(a, b) / 2);
        Assert.InRange(GeoMath.HaversineKm(half, b), GeoMath.HaversineKm(a, b) / 2 - 0.01, GeoMath.HaversineKm(a, b) / 2 + 0.01);
        Assert.Equal(b, GeoMath.StepTowards(a, b, 100));
    }

    [Fact]
    public void Travel_estimate_applies_documented_assumptions()
    {
        var t = TravelEstimator.EstimateTravelTime(10);
        Assert.Equal(10 * TravelEstimator.RoadDetourFactor / TravelEstimator.AverageUrbanSpeedKmh, t.TotalHours, 6);
    }

    [Theory]
    [InlineData(91, 0)]
    [InlineData(0, 181)]
    [InlineData(double.NaN, 0)]
    public void GeoPoint_rejects_out_of_range_coordinates(double lat, double lng) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new GeoPoint(lat, lng));
}
