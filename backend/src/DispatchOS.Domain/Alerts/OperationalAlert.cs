using DispatchOS.Domain.Common;

namespace DispatchOS.Domain.Alerts;

public enum AlertSeverity
{
    Info,
    Warning,
    Critical,
}

public enum AlertType
{
    DeliveryDelayed,
    DeliveryFailed,
    DriverLocationStale,
    VehicleBreakdown,
    DriverUnavailable,
    UnassignableOrder,
}

public sealed record OperationalAlertCreated(
    Guid OrganisationId, Guid AlertId, AlertType Type, AlertSeverity Severity, string Title,
    Guid? OrderId, Guid? DriverId, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// An operator-facing alert. <see cref="DeduplicationKey"/> is unique among open alerts in an
/// organisation (partial unique index), so duplicate detections never produce duplicate alerts.
/// </summary>
public sealed class OperationalAlert : AggregateRoot, IOrganisationScoped
{
    private OperationalAlert() { }

    public Guid OrganisationId { get; private set; }
    public AlertType Type { get; private set; }
    public AlertSeverity Severity { get; private set; }
    public string Title { get; private set; } = null!;
    public string Message { get; private set; } = null!;
    public Guid? OrderId { get; private set; }
    public Guid? DriverId { get; private set; }
    public string DeduplicationKey { get; private set; } = null!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? AcknowledgedAt { get; private set; }
    public Guid? AcknowledgedBy { get; private set; }
    public bool IsSimulated { get; private set; }

    public bool IsOpen => AcknowledgedAt is null;

    public static OperationalAlert Raise(Guid organisationId, AlertType type, AlertSeverity severity, string title,
        string message, string deduplicationKey, DateTimeOffset now, Guid? orderId = null, Guid? driverId = null,
        bool isSimulated = false)
    {
        var alert = new OperationalAlert
        {
            Id = Guid.CreateVersion7(now),
            OrganisationId = organisationId,
            Type = type,
            Severity = severity,
            Title = title,
            Message = message,
            OrderId = orderId,
            DriverId = driverId,
            DeduplicationKey = deduplicationKey,
            CreatedAt = now,
            IsSimulated = isSimulated,
        };
        alert.Raise(new OperationalAlertCreated(organisationId, alert.Id, type, severity, title, orderId, driverId, now));
        return alert;
    }

    public void Acknowledge(Guid userId, DateTimeOffset now)
    {
        if (!IsOpen) return;
        AcknowledgedAt = now;
        AcknowledgedBy = userId;
    }
}
