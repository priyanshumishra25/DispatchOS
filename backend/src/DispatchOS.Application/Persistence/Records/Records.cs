namespace DispatchOS.Application.Persistence.Records;

/// <summary>Append-only audit trail entry, written in the same transaction as the change it records.</summary>
public sealed class AuditEvent
{
    public Guid Id { get; set; }
    public Guid OrganisationId { get; set; }
    public string AggregateType { get; set; } = null!;
    public Guid AggregateId { get; set; }
    public Guid? ActorId { get; set; }
    public string ActorLabel { get; set; } = null!;
    public string Action { get; set; } = null!;
    public string? PreviousState { get; set; }
    public string? NewState { get; set; }
    /// <summary>JSON document with event-specific details (reason, driver, method…).</summary>
    public string? Data { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string CorrelationId { get; set; } = null!;
}

/// <summary>
/// Transactional outbox entry for durable asynchronous processing (alerts, notifications).
/// Claimed by workers with <c>FOR UPDATE SKIP LOCKED</c> and a lease, retried with
/// exponential backoff, and parked as failed after <c>MaxAttempts</c>.
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public Guid OrganisationId { get; set; }
    public string Type { get; set; } = null!;
    public string Payload { get; set; } = null!;
    public string CorrelationId { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public DateTimeOffset? FailedAt { get; set; }
    public string? LockedBy { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
}

/// <summary>Records that a handler has processed a message, making handlers idempotent.</summary>
public sealed class ProcessedMessage
{
    public Guid MessageId { get; set; }
    public string Handler { get; set; } = null!;
    public DateTimeOffset ProcessedAt { get; set; }
}

/// <summary>
/// Real-time event log. Each organisation has a gap-free, commit-ordered sequence allocated
/// under a row lock on <see cref="OrganisationEventStream"/>. SignalR relays tail this table,
/// and clients use the sequence to detect gaps, drop duplicates and reconcile.
/// </summary>
public sealed class StreamEvent
{
    public Guid OrganisationId { get; set; }
    public long Sequence { get; set; }
    public Guid EventId { get; set; }
    public string Type { get; set; } = null!;
    public string Payload { get; set; } = null!;
    public DateTimeOffset OccurredAt { get; set; }
    public string CorrelationId { get; set; } = null!;
}

public sealed class OrganisationEventStream
{
    public Guid OrganisationId { get; set; }
    public long LastSequence { get; set; }
}

public sealed class IdempotencyRecord
{
    public Guid OrganisationId { get; set; }
    public Guid UserId { get; set; }
    public string Key { get; set; } = null!;
    public string RequestHash { get; set; } = null!;
    public int? ResponseStatus { get; set; }
    public string? ResponseBody { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>A named, time-bounded lease used for leader election of singleton background jobs.</summary>
public sealed class JobLease
{
    public string Name { get; set; } = null!;
    public string Owner { get; set; } = null!;
    public DateTimeOffset ExpiresAt { get; set; }
    public long FencingToken { get; set; }
}

public sealed class TrackingEvent
{
    public long Id { get; set; }
    public Guid OrganisationId { get; set; }
    public Guid DriverId { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    /// <summary>"simulation" or "device". Simulated positions are never presented as GPS.</summary>
    public string Source { get; set; } = null!;
}

/// <summary>
/// A customer notification produced by the outbox. DispatchOS does not send real SMS/email:
/// the channel is recorded as "simulated" and nothing leaves the system.
/// </summary>
public sealed class CustomerNotification
{
    public Guid Id { get; set; }
    public Guid OrganisationId { get; set; }
    public Guid OrderId { get; set; }
    public string Channel { get; set; } = null!;
    public string Template { get; set; } = null!;
    public string Message { get; set; } = null!;
    public Guid SourceMessageId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
