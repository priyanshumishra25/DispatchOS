namespace DispatchOS.Domain.Common;

/// <summary>Marker for facts raised by aggregates and dispatched by the unit of work at commit.</summary>
public interface IDomainEvent
{
    Guid OrganisationId { get; }
    DateTimeOffset OccurredAt { get; }
}

/// <summary>
/// A domain event that represents a state change worth auditing. The unit of work writes an
/// <c>AuditEvent</c> row for each one in the same transaction as the change itself.
/// </summary>
public interface IAuditableEvent : IDomainEvent
{
    string AggregateType { get; }
    Guid AggregateId { get; }
    string Action { get; }
    string? PreviousState { get; }
    string? NewState { get; }
}

/// <summary>Base type for aggregates. Holds pending domain events until the unit of work collects them.</summary>
public abstract class AggregateRoot
{
    private readonly List<IDomainEvent> _domainEvents = [];

    public Guid Id { get; protected set; }

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    protected void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();
}

/// <summary>Owned by exactly one organisation; enforced by query filters and explicit checks.</summary>
public interface IOrganisationScoped
{
    Guid OrganisationId { get; }
}
