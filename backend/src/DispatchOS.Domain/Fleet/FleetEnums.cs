namespace DispatchOS.Domain.Fleet;

public enum DriverAvailability
{
    /// <summary>Off shift. Cannot receive work.</summary>
    Offline,
    /// <summary>On shift with no active assignments.</summary>
    Available,
    /// <summary>On shift with assignments, none loaded yet.</summary>
    Assigned,
    /// <summary>On shift and carrying at least one parcel.</summary>
    OnDelivery,
    /// <summary>On shift but temporarily unable to take work (break, breakdown, incident).</summary>
    Unavailable,
}

public enum VehicleType
{
    Bicycle,
    Motorcycle,
    Car,
    Van,
    Truck,
}

public enum VehicleStatus
{
    Active,
    Maintenance,
    Retired,
}
