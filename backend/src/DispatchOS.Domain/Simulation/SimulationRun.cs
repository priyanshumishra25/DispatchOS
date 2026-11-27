using DispatchOS.Domain.Common;

namespace DispatchOS.Domain.Simulation;

public enum SimulationStatus
{
    Running,
    Paused,
    Stopped,
}

public enum ScenarioKind
{
    NormalOperations,
    PeakHourSurge,
    DriverShortage,
    HighPriorityDelivery,
    VehicleBreakdown,
    DispatchContention,
}

public sealed record SimulationStateChanged(
    Guid OrganisationId, Guid RunId, ScenarioKind Scenario, SimulationStatus Status, int Speed, long Tick,
    DateTimeOffset OccurredAt) : IAuditableEvent
{
    public string AggregateType => "Simulation";
    public Guid AggregateId => RunId;
    public string Action => $"simulation.{Status.ToString().ToLowerInvariant()}";
    public string? PreviousState => null;
    public string? NewState => Status.ToString();
}

/// <summary>
/// A simulation run. Only one non-stopped run may exist per organisation (partial unique index).
/// <para>
/// Ownership: a worker advances a run only while it holds the lease
/// (<see cref="LeaseOwner"/>, <see cref="LeaseExpiresAt"/>). Each tick is applied with a
/// compare-and-set on <see cref="Tick"/>, so even a worker whose lease silently expired cannot
/// apply the same tick twice.
/// </para>
/// <para>
/// Simulated time is independent of wall-clock time: each tick advances
/// <see cref="SimulatedTime"/> by <see cref="SimulatedSecondsPerTick"/>; the speed multiplier only
/// changes how often ticks run.
/// </para>
/// </summary>
public sealed class SimulationRun : AggregateRoot, IOrganisationScoped
{
    public const int SimulatedSecondsPerTick = 20;
    public const double BaseTickIntervalMs = 2000;
    public static readonly int[] AllowedSpeeds = [1, 5, 10];

    private SimulationRun() { }

    public Guid OrganisationId { get; private set; }
    public ScenarioKind Scenario { get; private set; }
    public int Seed { get; private set; }
    public int Speed { get; private set; }
    public SimulationStatus Status { get; private set; }
    public long Tick { get; private set; }
    public DateTimeOffset SimulatedStart { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? StoppedAt { get; private set; }
    public string? LeaseOwner { get; private set; }
    public DateTimeOffset? LeaseExpiresAt { get; private set; }

    /// <summary>Opaque JSON state owned by the simulation engine (driver delays, counters).</summary>
    public string EngineState { get; private set; } = "{}";
    public Guid? StartedBy { get; private set; }
    public int Version { get; private set; }

    public DateTimeOffset SimulatedTime => SimulatedStart.AddSeconds(Tick * SimulatedSecondsPerTick);

    public DateTimeOffset? PausedAt { get; private set; }

    /// <summary>Wall-clock interval between ticks at the current speed (1x = 2 s).</summary>
    public TimeSpan TickInterval => TimeSpan.FromMilliseconds(BaseTickIntervalMs / Speed);

    /// <summary>How many times faster than real time the simulated clock runs (10× at 1x speed).</summary>
    public double TimeCompression => SimulatedSecondsPerTick / (BaseTickIntervalMs / 1000.0) * Speed;

    /// <summary>Converts a simulated duration into the equivalent wall-clock duration at the current speed.</summary>
    public TimeSpan ToWallClock(TimeSpan simulated) => TimeSpan.FromTicks((long)(simulated.Ticks / TimeCompression));

    public static SimulationRun Start(Guid organisationId, ScenarioKind scenario, int seed, int speed,
        DateTimeOffset now, Guid? startedBy)
    {
        ValidateSpeed(speed);
        var run = new SimulationRun
        {
            Id = Guid.CreateVersion7(now),
            OrganisationId = organisationId,
            Scenario = scenario,
            Seed = seed,
            Speed = speed,
            Status = SimulationStatus.Running,
            // Simulated clock starts at 08:00 Sydney time (22:00 UTC the previous day) on a fixed date,
            // so runs with the same seed are reproducible regardless of when they are started.
            SimulatedStart = new DateTimeOffset(2026, 3, 1, 21, 0, 0, TimeSpan.Zero),
            StartedAt = now,
            UpdatedAt = now,
            StartedBy = startedBy,
            Version = 1,
        };
        run.RaiseChanged(now);
        return run;
    }

    public void Pause(DateTimeOffset now)
    {
        if (Status != SimulationStatus.Running)
            throw DomainException.Conflict("simulation.not_running", "Only a running simulation can be paused.");
        Status = SimulationStatus.Paused;
        PausedAt = now;
        Touch(now);
    }

    /// <summary>Resumes and returns how long the run was paused (used to shift wall-clock deadlines).</summary>
    public TimeSpan Resume(DateTimeOffset now)
    {
        if (Status != SimulationStatus.Paused)
            throw DomainException.Conflict("simulation.not_paused", "Only a paused simulation can be resumed.");
        var paused = PausedAt is { } p ? now - p : TimeSpan.Zero;
        Status = SimulationStatus.Running;
        PausedAt = null;
        Touch(now);
        return paused;
    }

    public void Stop(DateTimeOffset now)
    {
        if (Status == SimulationStatus.Stopped) return;
        Status = SimulationStatus.Stopped;
        StoppedAt = now;
        LeaseOwner = null;
        LeaseExpiresAt = null;
        Touch(now);
    }

    public void ChangeSpeed(int speed, DateTimeOffset now)
    {
        ValidateSpeed(speed);
        if (Status == SimulationStatus.Stopped)
            throw DomainException.Conflict("simulation.stopped", "The simulation has stopped.");
        Speed = speed;
        Touch(now);
    }

    private void Touch(DateTimeOffset now)
    {
        UpdatedAt = now;
        Version++;
        RaiseChanged(now);
    }

    private void RaiseChanged(DateTimeOffset now) =>
        Raise(new SimulationStateChanged(OrganisationId, Id, Scenario, Status, Speed, Tick, now));

    private static void ValidateSpeed(int speed)
    {
        if (!AllowedSpeeds.Contains(speed))
            throw new DomainException("simulation.invalid_speed", "Speed must be 1, 5 or 10.");
    }
}
