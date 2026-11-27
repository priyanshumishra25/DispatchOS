namespace DispatchOS.Domain.Organisations;

public enum OrganisationStatus
{
    Active,
    Suspended,
}

/// <summary>A tenant. Every operational row carries an OrganisationId.</summary>
public sealed class Organisation
{
    private Organisation() { }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;
    public OrganisationStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static Organisation Create(string name, DateTimeOffset now, Guid? id = null) => new()
    {
        Id = id ?? Guid.CreateVersion7(now),
        Name = name.Trim(),
        Status = OrganisationStatus.Active,
        CreatedAt = now,
    };
}
