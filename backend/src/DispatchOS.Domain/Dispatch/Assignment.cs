using DispatchOS.Domain.Common;

namespace DispatchOS.Domain.Dispatch;

public enum AssignmentMethod
{
    Manual,
    Automatic,
    Simulation,
}

public enum AssignmentStatus
{
    /// <summary>The driver currently holds the order. At most one per order (partial unique index).</summary>
    Active,
    Completed,
    Released,
    Failed,
    Cancelled,
}

/// <summary>
/// The record of a driver holding an order. History is preserved: a reassignment closes the
/// active assignment (Released) and opens a new one.
/// </summary>
public sealed class Assignment : IOrganisationScoped
{
    private Assignment() { }

    public Guid Id { get; private set; }
    public Guid OrganisationId { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid DriverId { get; private set; }

    /// <summary>User who made the assignment; null when made by the system (auto-dispatch, simulator).</summary>
    public Guid? AssignedBy { get; private set; }
    public AssignmentMethod AssignmentMethod { get; private set; }
    public AssignmentStatus Status { get; private set; }
    public DateTimeOffset AssignedAt { get; private set; }
    public DateTimeOffset? ReleasedAt { get; private set; }
    public string? ReleaseReason { get; private set; }

    /// <summary>Dispatch score at assignment time (automatic assignments only).</summary>
    public double? Score { get; private set; }

    /// <summary>JSON explanation of the scoring factors, persisted for later investigation.</summary>
    public string? Explanation { get; private set; }
    public int Version { get; private set; }

    public static Assignment Open(Guid organisationId, Guid orderId, Guid driverId, Guid? assignedBy,
        AssignmentMethod method, DateTimeOffset now, double? score = null, string? explanation = null) => new()
    {
        Id = Guid.CreateVersion7(now),
        OrganisationId = organisationId,
        OrderId = orderId,
        DriverId = driverId,
        AssignedBy = assignedBy,
        AssignmentMethod = method,
        Status = AssignmentStatus.Active,
        AssignedAt = now,
        Score = score,
        Explanation = explanation,
        Version = 1,
    };

    public void Close(AssignmentStatus outcome, DateTimeOffset now, string? reason = null)
    {
        if (Status != AssignmentStatus.Active)
            throw DomainException.Conflict("assignment.not_active", "The assignment is no longer active.");
        if (outcome == AssignmentStatus.Active)
            throw new ArgumentException("Cannot close an assignment as Active.", nameof(outcome));
        Status = outcome;
        ReleasedAt = now;
        ReleaseReason = reason;
        Version++;
    }
}
