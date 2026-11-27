using System.Security.Cryptography;
using System.Text;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Geo;
using DispatchOS.Domain.Orders;

namespace DispatchOS.Domain.Simulation;

public sealed class SimDriver
{
    public required Guid Id { get; init; }
    public required string CallSign { get; init; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DriverAvailability Status { get; set; }
    public int Capacity { get; init; }
    public Guid? VehicleId { get; init; }
    public VehicleType? VehicleType { get; init; }
    public decimal? VehicleCapacityKg { get; init; }
    public bool VehicleOperational { get; set; } = true;
    public GeoPoint Position => new(Latitude, Longitude);
    public bool OnDuty => Status is not (DriverAvailability.Offline or DriverAvailability.Unavailable);
}

public sealed class SimOrder
{
    public required Guid Id { get; init; }
    public required string ReferenceNumber { get; init; }
    public OrderStatus Status { get; set; }
    public Guid? DriverId { get; set; }
    public required GeoPoint Pickup { get; init; }
    public required GeoPoint Dropoff { get; init; }
    public OrderPriority Priority { get; init; }
    public decimal WeightKg { get; init; }
    public DateTimeOffset SimDeliverBy { get; init; }
    public DateTimeOffset SimCreatedAt { get; init; }
    public long AssignSeq { get; set; }
    public int Attempts { get; set; }
    /// <summary>Created by this simulation run; only managed orders are created, dispatched and re-queued by the engine.</summary>
    public bool Managed { get; init; } = true;
}

public sealed class SimWorld
{
    public required long Tick { get; init; }
    public required DateTimeOffset SimTime { get; init; }
    public List<SimDriver> Drivers { get; init; } = [];
    public List<SimOrder> Orders { get; init; } = [];

    public int ActiveCount(Guid driverId) => Orders.Count(o => o.DriverId == driverId && OrderStateMachine.HoldsDriverCapacity(o.Status));
    public int LoadedCount(Guid driverId) => Orders.Count(o => o.DriverId == driverId && OrderStateMachine.IsLoaded(o.Status));
}

public sealed class DriverSimState
{
    public long DelayedUntilTick { get; set; }
    public long UnavailableUntilTick { get; set; }
    public bool BrokenDown { get; set; }
}

public sealed class SimStats
{
    public int Created { get; set; }
    public int Assigned { get; set; }
    public int Delivered { get; set; }
    public int DeliveredOnTime { get; set; }
    public int Failed { get; set; }
    public int Requeued { get; set; }
    public int Delays { get; set; }
    public int Unavailability { get; set; }
    public int Breakdowns { get; set; }
    public int ContendedAttempts { get; set; }
    public int Conflicts { get; set; }
    public int ApplyFailures { get; set; }
    public double TotalPickupKm { get; set; }
    public double TotalDeliveryMinutes { get; set; }
}

/// <summary>Engine-owned state persisted between ticks (as JSON on the run).</summary>
public sealed class EngineState
{
    public bool Bootstrapped { get; set; }
    public int OrdersCreated { get; set; }
    public long AssignSeq { get; set; }
    public Dictionary<string, DriverSimState> Drivers { get; set; } = new(StringComparer.Ordinal);
    public SimStats Stats { get; set; } = new();

    public DriverSimState For(string callSign)
    {
        if (!Drivers.TryGetValue(callSign, out var s)) Drivers[callSign] = s = new DriverSimState();
        return s;
    }
}

public enum SimOrderStep
{
    StartPickup,
    ConfirmPickup,
    StartTransit,
    Deliver,
    Fail,
    Requeue,
}

public abstract record SimAction;
public sealed record SetOnDutyAction(Guid DriverId, string CallSign) : SimAction;
public sealed record DriverMove(Guid DriverId, double Latitude, double Longitude);
public sealed record MoveDriversAction(IReadOnlyList<DriverMove> Moves) : SimAction;
public sealed record CreateOrderAction(Guid OrderId, string ReferenceNumber, string CustomerName, Location Pickup,
    Location Dropoff, OrderPriority Priority, decimal WeightKg, DateTimeOffset SimDeliverBy) : SimAction;
public sealed record AdvanceOrderAction(Guid OrderId, string ReferenceNumber, SimOrderStep Step, string? Reason) : SimAction;
public sealed record AssignOrderAction(Guid OrderId, Guid DriverId, ScoredCandidate Candidate, DispatchDecision Decision) : SimAction;
/// <summary>Several virtual dispatchers try to assign the same order to different drivers at the same instant.</summary>
public sealed record ContendedAssignAction(Guid OrderId, IReadOnlyList<Guid> DriverIds, AssignOrderAction Expected) : SimAction;
public sealed record DriverUnavailableAction(Guid DriverId, string CallSign, string Reason, bool FailLoaded, bool Breakdown) : SimAction;

public sealed record TickPlan(IReadOnlyList<SimAction> Actions);

public static class DeterministicIds
{
    /// <summary>Stable GUID (RFC 9562 version 8) from a run id, a kind and an ordinal.</summary>
    public static Guid For(Guid runId, string kind, long ordinal)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{runId:N}/{kind}/{ordinal}"), hash);
        var bytes = hash[..16].ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80); // version 8 (little-endian layout of Guid)
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC variant
        return new Guid(bytes);
    }
}
