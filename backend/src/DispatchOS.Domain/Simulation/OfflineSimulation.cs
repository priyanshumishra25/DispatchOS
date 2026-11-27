using System.Security.Cryptography;
using System.Text;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;

namespace DispatchOS.Domain.Simulation;

public sealed record OfflineRunResult(
    ScenarioKind Scenario, DispatchStrategyKind Strategy, int Seed, int Ticks, double SimulatedHours,
    int Created, int Assigned, int Delivered, int DeliveredOnTime, int Failed, int PendingAtEnd, int MaxPending,
    double? OnTimeRate, double? AverageDeliveryMinutes, double? AveragePickupKm, double AverageUtilisation, string TraceHash);

/// <summary>
/// Runs the engine entirely in memory, with no database. Used to compare dispatch strategies on
/// identical demand, and to verify determinism (same inputs ⇒ same trace hash).
/// </summary>
public static class OfflineSimulation
{
    public static readonly Guid OfflineRunId = new("00000000-0000-0000-0000-00000000d15a");

    public static OfflineRunResult Run(ScenarioKind kind, int seed, int ticks, DispatchStrategyKind strategy)
    {
        var scenario = ScenarioCatalog.Get(kind);
        var start = new DateTimeOffset(2026, 3, 1, 21, 0, 0, TimeSpan.Zero);
        var drivers = SimulationEngine.GenerateFleet(scenario, seed, OfflineRunId).Select(f => new SimDriver
        {
            Id = f.DriverId, CallSign = f.CallSign, Latitude = f.Start.Latitude, Longitude = f.Start.Longitude,
            Status = DriverAvailability.Offline, Capacity = f.Capacity, VehicleId = f.VehicleId,
            VehicleType = f.VehicleType, VehicleCapacityKg = f.VehicleCapacityKg,
        }).ToList();
        var orders = new List<SimOrder>();
        var state = new EngineState();
        var trace = new StringBuilder();
        var maxPending = 0;
        double utilisationSum = 0;

        for (long tick = 0; tick < ticks; tick++)
        {
            var world = new SimWorld
            {
                Tick = tick, SimTime = start.AddSeconds(tick * SimulationRun.SimulatedSecondsPerTick),
                Drivers = drivers, Orders = orders,
            };
            var plan = SimulationEngine.Plan(scenario, seed, OfflineRunId, world, state, strategy);
            foreach (var a in plan.Actions) Trace(trace, tick, a);
            // Drop finished orders to keep the world small (mirrors what the live runner loads).
            orders.RemoveAll(o => o.Status is OrderStatus.Delivered or OrderStatus.Cancelled ||
                                  (o.Status == OrderStatus.Failed && o.Attempts >= DeliveryOrder.MaxDeliveryAttempts));
            foreach (var d in drivers.Where(d => d.OnDuty))
                d.Status = world.LoadedCount(d.Id) > 0 ? DriverAvailability.OnDelivery
                    : world.ActiveCount(d.Id) > 0 ? DriverAvailability.Assigned : DriverAvailability.Available;
            maxPending = Math.Max(maxPending, orders.Count(o => o.Status == OrderStatus.Pending));
            var onDuty = drivers.Count(d => d.OnDuty);
            utilisationSum += onDuty == 0 ? 0 : (double)drivers.Count(d => d.OnDuty && world.ActiveCount(d.Id) > 0) / onDuty;
        }

        var s = state.Stats;
        return new OfflineRunResult(kind, strategy, seed, ticks, Math.Round(ticks * SimulationRun.SimulatedSecondsPerTick / 3600.0, 2),
            s.Created, s.Assigned, s.Delivered, s.DeliveredOnTime, s.Failed, orders.Count(o => o.Status == OrderStatus.Pending), maxPending,
            s.Delivered == 0 ? null : Math.Round((double)s.DeliveredOnTime / s.Delivered, 4),
            s.Delivered == 0 ? null : Math.Round(s.TotalDeliveryMinutes / s.Delivered, 1),
            s.Assigned == 0 ? null : Math.Round(s.TotalPickupKm / s.Assigned, 3),
            Math.Round(utilisationSum / Math.Max(1, ticks), 4),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trace.ToString())))[..16]);
    }

    private static void Trace(StringBuilder sb, long tick, SimAction a)
    {
        sb.Append(tick).Append('|');
        switch (a)
        {
            case MoveDriversAction m:
                foreach (var mv in m.Moves) sb.Append(mv.DriverId.ToString("N")[..8]).Append(':').Append(mv.Latitude.ToString("F6"))
                    .Append(',').Append(mv.Longitude.ToString("F6")).Append(';');
                break;
            case AssignOrderAction x: sb.Append("A:").Append(x.OrderId).Append("->").Append(x.DriverId); break;
            case ContendedAssignAction c: sb.Append("C:").Append(c.OrderId).Append("->").Append(c.Expected.DriverId); break;
            default: sb.Append(a); break;
        }
        sb.Append('\n');
    }
}
