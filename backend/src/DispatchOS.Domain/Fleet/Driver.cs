using DispatchOS.Domain.Common;
using DispatchOS.Domain.Geo;

namespace DispatchOS.Domain.Fleet;

/// <summary>
/// A driver and their workload.
/// <para>
/// Capacity model: <see cref="MaximumCapacity"/> is the number of orders a driver may hold
/// concurrently (an order holds capacity from Assigned until it is Delivered, Failed, Cancelled
/// or released). <see cref="ActiveAssignmentCount"/> is maintained transactionally while the
/// driver row is locked, and a PostgreSQL CHECK constraint guarantees it never exceeds capacity.
/// </para>
/// <para>
/// Availability: Offline and Unavailable are set explicitly ("duty" states). While on duty the
/// status is derived from workload: Available (no work) → Assigned (work, none loaded) →
/// OnDelivery (carrying at least one parcel).
/// </para>
/// </summary>
public sealed class Driver : AggregateRoot, IOrganisationScoped
{
    public const int MaxCapacityLimit = 10;

    private Driver() { }

    public Guid OrganisationId { get; private set; }
    public Guid? UserId { get; private set; }
    public string Name { get; private set; } = null!;
    public string CallSign { get; private set; } = null!;
    public DriverAvailability AvailabilityStatus { get; private set; }
    public int MaximumCapacity { get; private set; }
    public int ActiveAssignmentCount { get; private set; }
    public int LoadedOrderCount { get; private set; }
    public Guid? AssignedVehicleId { get; private set; }
    public double? LastKnownLatitude { get; private set; }
    public double? LastKnownLongitude { get; private set; }
    public DateTimeOffset? LastLocationUpdate { get; private set; }
    public bool IsSimulated { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public int Version { get; private set; }

    public GeoPoint? LastKnownLocation =>
        LastKnownLatitude is { } lat && LastKnownLongitude is { } lng ? new GeoPoint(lat, lng) : null;

    public bool IsOnDuty => AvailabilityStatus is not (DriverAvailability.Offline or DriverAvailability.Unavailable);

    public int RemainingCapacity => MaximumCapacity - ActiveAssignmentCount;

    public static Driver Create(Guid organisationId, string name, string callSign, int maximumCapacity,
        DateTimeOffset now, Guid? userId = null, bool isSimulated = false, Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("driver.name_required", "Driver name is required.");
        if (string.IsNullOrWhiteSpace(callSign))
            throw new DomainException("driver.callsign_required", "Call sign is required.");
        ValidateCapacity(maximumCapacity);
        var driver = new Driver
        {
            Id = id ?? Guid.CreateVersion7(now),
            OrganisationId = organisationId,
            UserId = userId,
            Name = name.Trim(),
            CallSign = callSign.Trim().ToUpperInvariant(),
            AvailabilityStatus = DriverAvailability.Offline,
            MaximumCapacity = maximumCapacity,
            IsSimulated = isSimulated,
            CreatedAt = now,
            Version = 1,
        };
        driver.Raise(new DriverCreated(organisationId, driver.Id, driver.CallSign, now));
        return driver;
    }

    public void EnsureVersion(int? expectedVersion)
    {
        if (expectedVersion is { } v && v != Version)
            throw DomainException.Conflict("driver.version_mismatch",
                $"Driver {CallSign} has changed (expected version {v}, current {Version}). Reload and retry.");
    }

    public void UpdateProfile(string name, int maximumCapacity)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("driver.name_required", "Driver name is required.");
        ValidateCapacity(maximumCapacity);
        if (maximumCapacity < ActiveAssignmentCount)
            throw DomainException.Conflict("driver.capacity_below_workload",
                $"Capacity cannot be reduced below the current workload ({ActiveAssignmentCount}).");
        Name = name.Trim();
        MaximumCapacity = maximumCapacity;
        Version++;
    }

    public void AssignVehicle(Vehicle? vehicle)
    {
        if (vehicle is not null && vehicle.OrganisationId != OrganisationId)
            throw DomainException.NotFound("vehicle", vehicle.Id);
        if (ActiveAssignmentCount > 0)
            throw DomainException.Conflict("driver.has_active_work", "A vehicle cannot be changed while the driver has active assignments.");
        AssignedVehicleId = vehicle?.Id;
        Version++;
    }

    /// <summary>
    /// Validates that this driver can take <paramref name="weightKg"/> right now.
    /// Throws a <see cref="DomainException"/> describing the first failed rule.
    /// </summary>
    public void EnsureCanAccept(decimal weightKg, Vehicle? vehicle)
    {
        if (!IsOnDuty)
            throw DomainException.Conflict("driver.not_available", $"Driver {CallSign} is {AvailabilityStatus}.");
        if (ActiveAssignmentCount >= MaximumCapacity)
            throw DomainException.Conflict("driver.capacity_exceeded",
                $"Driver {CallSign} is at capacity ({ActiveAssignmentCount}/{MaximumCapacity}).");
        if (vehicle is null || AssignedVehicleId != vehicle.Id)
            throw new DomainException("driver.no_vehicle", $"Driver {CallSign} has no assigned vehicle.");
        if (vehicle.OperationalStatus != VehicleStatus.Active)
            throw DomainException.Conflict("vehicle.not_operational", $"Vehicle {vehicle.Registration} is {vehicle.OperationalStatus}.");
        if (!vehicle.CanCarry(weightKg))
            throw new DomainException("vehicle.over_capacity",
                $"Vehicle {vehicle.Registration} carries at most {vehicle.CapacityKg} kg; the order weighs {weightKg} kg.");
    }

    public bool CanAccept(decimal weightKg, Vehicle? vehicle)
    {
        try { EnsureCanAccept(weightKg, vehicle); return true; }
        catch (DomainException) { return false; }
    }

    public void ReserveCapacity(decimal weightKg, Vehicle? vehicle, DateTimeOffset now)
    {
        EnsureCanAccept(weightKg, vehicle);
        ActiveAssignmentCount++;
        Version++;
        RecalculateStatus(now, null);
    }

    public void MarkLoaded(DateTimeOffset now)
    {
        if (LoadedOrderCount >= ActiveAssignmentCount)
            throw new InvalidOperationException($"Driver {CallSign} loaded count would exceed active assignments.");
        LoadedOrderCount++;
        Version++;
        RecalculateStatus(now, null);
    }

    /// <summary>Frees one capacity slot when an order completes, fails, is cancelled or released.</summary>
    public void ReleaseCapacity(bool wasLoaded, DateTimeOffset now, string? reason = null)
    {
        if (ActiveAssignmentCount == 0)
            throw new InvalidOperationException($"Driver {CallSign} has no active assignments to release.");
        ActiveAssignmentCount--;
        if (wasLoaded) LoadedOrderCount--;
        Version++;
        RecalculateStatus(now, reason);
    }

    public void GoOnDuty(DateTimeOffset now)
    {
        if (IsOnDuty) return;
        SetStatus(DeriveWorkStatus(), now, "Started shift");
    }

    public void GoOffline(DateTimeOffset now)
    {
        if (ActiveAssignmentCount > 0)
            throw DomainException.Conflict("driver.has_active_work",
                $"Driver {CallSign} still holds {ActiveAssignmentCount} assignment(s). Reassign them first.");
        SetStatus(DriverAvailability.Offline, now, "Ended shift");
    }

    /// <summary>The caller must release reassignable work and resolve loaded parcels first.</summary>
    public void MarkUnavailable(string reason, DateTimeOffset now)
    {
        if (LoadedOrderCount > 0 || ActiveAssignmentCount > 0)
            throw DomainException.Conflict("driver.has_active_work",
                $"Driver {CallSign} still holds {ActiveAssignmentCount} assignment(s).");
        SetStatus(DriverAvailability.Unavailable, now, reason);
    }

    public void UpdateLocation(GeoPoint point, DateTimeOffset at)
    {
        // Out-of-order location reports are ignored: the latest timestamp wins.
        if (LastLocationUpdate is { } last && at < last) return;
        LastKnownLatitude = point.Latitude;
        LastKnownLongitude = point.Longitude;
        LastLocationUpdate = at;
    }

    private DriverAvailability DeriveWorkStatus() =>
        LoadedOrderCount > 0 ? DriverAvailability.OnDelivery
        : ActiveAssignmentCount > 0 ? DriverAvailability.Assigned
        : DriverAvailability.Available;

    private void RecalculateStatus(DateTimeOffset now, string? reason)
    {
        if (!IsOnDuty) return;
        SetStatus(DeriveWorkStatus(), now, reason);
    }

    private void SetStatus(DriverAvailability next, DateTimeOffset now, string? reason)
    {
        if (next == AvailabilityStatus) return;
        var previous = AvailabilityStatus;
        AvailabilityStatus = next;
        Version++;
        Raise(new DriverAvailabilityChanged(OrganisationId, Id, CallSign, previous, next, reason, now));
    }

    private static void ValidateCapacity(int capacity)
    {
        if (capacity is < 1 or > MaxCapacityLimit)
            throw new DomainException("driver.invalid_capacity", $"Capacity must be between 1 and {MaxCapacityLimit}.");
    }
}
