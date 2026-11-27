using DispatchOS.Domain.Common;

namespace DispatchOS.Domain.Fleet;

public sealed record DriverAvailabilityChanged(
    Guid OrganisationId, Guid DriverId, string CallSign, DriverAvailability From, DriverAvailability To,
    string? Reason, DateTimeOffset OccurredAt) : IAuditableEvent
{
    public string AggregateType => "Driver";
    public Guid AggregateId => DriverId;
    public string Action => $"driver.{To.ToString().ToLowerInvariant()}";
    public string? PreviousState => From.ToString();
    public string? NewState => To.ToString();
}

public sealed record DriverCreated(Guid OrganisationId, Guid DriverId, string CallSign, DateTimeOffset OccurredAt)
    : IAuditableEvent
{
    public string AggregateType => "Driver";
    public Guid AggregateId => DriverId;
    public string Action => "driver.created";
    public string? PreviousState => null;
    public string? NewState => nameof(DriverAvailability.Offline);
}
