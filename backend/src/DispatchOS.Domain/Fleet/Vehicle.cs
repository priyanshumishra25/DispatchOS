using DispatchOS.Domain.Common;

namespace DispatchOS.Domain.Fleet;

public sealed class Vehicle : AggregateRoot, IOrganisationScoped
{
    private Vehicle() { }

    public Guid OrganisationId { get; private set; }
    public string Registration { get; private set; } = null!;
    public VehicleType VehicleType { get; private set; }

    /// <summary>Maximum payload in kilograms. A single order heavier than this is ineligible.</summary>
    public decimal CapacityKg { get; private set; }
    public VehicleStatus OperationalStatus { get; private set; }
    public bool IsSimulated { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public int Version { get; private set; }

    public static Vehicle Create(Guid organisationId, string registration, VehicleType type, decimal capacityKg,
        DateTimeOffset now, bool isSimulated = false, Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(registration))
            throw new DomainException("vehicle.registration_required", "Registration is required.");
        if (capacityKg <= 0 || capacityKg > 30000)
            throw new DomainException("vehicle.invalid_capacity", "Capacity must be between 0 and 30,000 kg.");
        return new Vehicle
        {
            Id = id ?? Guid.CreateVersion7(now),
            OrganisationId = organisationId,
            Registration = registration.Trim().ToUpperInvariant(),
            VehicleType = type,
            CapacityKg = capacityKg,
            OperationalStatus = VehicleStatus.Active,
            IsSimulated = isSimulated,
            CreatedAt = now,
            Version = 1,
        };
    }

    public static decimal DefaultCapacityKg(VehicleType type) => type switch
    {
        VehicleType.Bicycle => 15m,
        VehicleType.Motorcycle => 30m,
        VehicleType.Car => 150m,
        VehicleType.Van => 900m,
        VehicleType.Truck => 4000m,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public bool CanCarry(decimal weightKg) => OperationalStatus == VehicleStatus.Active && weightKg <= CapacityKg;

    public void Update(VehicleType type, decimal capacityKg, int expectedVersion)
    {
        EnsureVersion(expectedVersion);
        if (capacityKg <= 0 || capacityKg > 30000)
            throw new DomainException("vehicle.invalid_capacity", "Capacity must be between 0 and 30,000 kg.");
        VehicleType = type;
        CapacityKg = capacityKg;
        Version++;
    }

    public void SetStatus(VehicleStatus status)
    {
        if (OperationalStatus == VehicleStatus.Retired && status != VehicleStatus.Retired)
            throw new DomainException("vehicle.retired", "A retired vehicle cannot return to service.");
        OperationalStatus = status;
        Version++;
    }

    public void EnsureVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
            throw DomainException.Conflict("vehicle.version_mismatch", "The vehicle has changed. Reload and retry.");
    }
}
