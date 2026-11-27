using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Geo;
using DispatchOS.Domain.Simulation;

namespace DispatchOS.UnitTests.Simulation;

public class Pcg32Tests
{
    [Fact]
    public void Same_seed_and_stream_produce_identical_sequences()
    {
        var a = Pcg32.ForTick(42, 7);
        var b = Pcg32.ForTick(42, 7);
        for (var i = 0; i < 1000; i++) Assert.Equal(a.NextUInt(), b.NextUInt());
    }

    [Fact]
    public void Different_ticks_produce_different_streams()
    {
        var a = Pcg32.ForTick(42, 1);
        var b = Pcg32.ForTick(42, 2);
        Assert.NotEqual(Enumerable.Range(0, 8).Select(_ => a.NextUInt()), Enumerable.Range(0, 8).Select(_ => b.NextUInt()));
    }

    [Fact]
    public void Known_answer_is_stable_across_runtimes()
    {
        // Guards against accidental changes to the generator that would silently break reproducibility.
        var r = new Pcg32(42, 54);
        Assert.Equal([0xa15c02b7u, 0x7b47f409u, 0xba1d3330u], new[] { r.NextUInt(), r.NextUInt(), r.NextUInt() });
    }

    [Fact]
    public void Next_stays_within_bounds_and_covers_the_range()
    {
        var r = Pcg32.ForTick(1, 1);
        var seen = new HashSet<int>();
        for (var i = 0; i < 2000; i++)
        {
            var v = r.Next(3, 9);
            Assert.InRange(v, 3, 8);
            seen.Add(v);
        }
        Assert.Equal(6, seen.Count);
    }
}

public class SimulationEngineTests
{
    [Fact]
    public void Generated_points_stay_inside_the_sydney_bounds()
    {
        var rng = Pcg32.ForTick(7, 0);
        foreach (var zone in SydneyGeography.Zones)
            for (var i = 0; i < 500; i++)
            {
                var p = SydneyGeography.RandomPoint(zone, rng);
                Assert.True(SydneyGeography.InBounds(p));
                Assert.True(GeoMath.HaversineKm(p, zone.Centre) <= zone.RadiusKm + 0.01);
            }
    }

    [Fact]
    public void Fleet_generation_is_deterministic_for_a_seed()
    {
        var s = ScenarioCatalog.Get(ScenarioKind.NormalOperations);
        var run = Guid.NewGuid();
        var a = SimulationEngine.GenerateFleet(s, 42, run);
        var b = SimulationEngine.GenerateFleet(s, 42, run);
        Assert.Equal(50, a.Count);
        Assert.Equal(a, b);
        Assert.NotEqual(a.Select(x => x.Name), SimulationEngine.GenerateFleet(s, 43, run).Select(x => x.Name));
    }

    [Fact]
    public void Same_seed_produces_identical_runs()
    {
        var a = OfflineSimulation.Run(ScenarioKind.NormalOperations, 42, 150, DispatchStrategyKind.Weighted);
        var b = OfflineSimulation.Run(ScenarioKind.NormalOperations, 42, 150, DispatchStrategyKind.Weighted);
        Assert.Equal(a, b);
        Assert.Equal(a.TraceHash, b.TraceHash);
    }

    [Fact]
    public void Different_seeds_produce_different_runs()
    {
        var a = OfflineSimulation.Run(ScenarioKind.NormalOperations, 1, 100, DispatchStrategyKind.Weighted);
        var b = OfflineSimulation.Run(ScenarioKind.NormalOperations, 2, 100, DispatchStrategyKind.Weighted);
        Assert.NotEqual(a.TraceHash, b.TraceHash);
    }

    [Theory]
    [InlineData(ScenarioKind.NormalOperations)]
    [InlineData(ScenarioKind.PeakHourSurge)]
    [InlineData(ScenarioKind.DriverShortage)]
    [InlineData(ScenarioKind.HighPriorityDelivery)]
    [InlineData(ScenarioKind.VehicleBreakdown)]
    [InlineData(ScenarioKind.DispatchContention)]
    public void Every_scenario_runs_and_makes_progress(ScenarioKind kind)
    {
        var r = OfflineSimulation.Run(kind, 42, 240, DispatchStrategyKind.Weighted);
        Assert.True(r.Created >= ScenarioCatalog.Get(kind).InitialOrders);
        Assert.True(r.Assigned > 0);
        Assert.True(r.Delivered > 0);
    }

    [Fact]
    public void Breakdown_scenario_breaks_vehicles_and_contention_scenario_contends()
    {
        var engineState = RunAndGetState(ScenarioKind.VehicleBreakdown, 60);
        Assert.Equal(ScenarioCatalog.Get(ScenarioKind.VehicleBreakdown).BreakdownCount, engineState.Stats.Breakdowns);
        Assert.True(RunAndGetState(ScenarioKind.DispatchContention, 10).Stats.ContendedAttempts > 0);
    }

    [Fact]
    public void Engine_never_over_commits_driver_capacity()
    {
        var scenario = ScenarioCatalog.Get(ScenarioKind.PeakHourSurge);
        var (world, state) = NewWorld(scenario);
        for (long t = 0; t < 200; t++)
        {
            var w = new SimWorld { Tick = t, SimTime = world.SimTime.AddSeconds(t * 20), Drivers = world.Drivers, Orders = world.Orders };
            SimulationEngine.Plan(scenario, 9, Guid.Empty, w, state);
            foreach (var d in w.Drivers) Assert.True(w.ActiveCount(d.Id) <= d.Capacity, $"{d.CallSign} over capacity at tick {t}");
        }
    }

    private static EngineState RunAndGetState(ScenarioKind kind, int ticks)
    {
        var scenario = ScenarioCatalog.Get(kind);
        var (world, state) = NewWorld(scenario);
        for (long t = 0; t < ticks; t++)
            SimulationEngine.Plan(scenario, 42, Guid.Empty,
                new SimWorld { Tick = t, SimTime = world.SimTime.AddSeconds(t * 20), Drivers = world.Drivers, Orders = world.Orders }, state);
        return state;
    }

    private static (SimWorld World, EngineState State) NewWorld(ScenarioDefinition s)
    {
        var drivers = SimulationEngine.GenerateFleet(s, 42, Guid.Empty).Select(f => new SimDriver
        {
            Id = f.DriverId, CallSign = f.CallSign, Latitude = f.Start.Latitude, Longitude = f.Start.Longitude,
            Status = Domain.Fleet.DriverAvailability.Offline, Capacity = f.Capacity, VehicleId = f.VehicleId,
            VehicleType = f.VehicleType, VehicleCapacityKg = f.VehicleCapacityKg,
        }).ToList();
        return (new SimWorld { Tick = 0, SimTime = new DateTimeOffset(2026, 3, 1, 21, 0, 0, TimeSpan.Zero), Drivers = drivers }, new EngineState());
    }
}
