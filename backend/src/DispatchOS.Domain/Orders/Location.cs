using DispatchOS.Domain.Geo;

namespace DispatchOS.Domain.Orders;

/// <summary>A pickup or drop-off location. Coordinates are WGS-84.</summary>
public sealed record Location
{
    public Location(string address, double latitude, double longitude, string? zone = null)
    {
        if (string.IsNullOrWhiteSpace(address))
            throw new Common.DomainException("location.address_required", "An address is required.");
        _ = new GeoPoint(latitude, longitude); // validates ranges
        Address = address.Trim();
        Latitude = latitude;
        Longitude = longitude;
        Zone = zone;
    }

    public string Address { get; init; }
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public string? Zone { get; init; }

    public GeoPoint Point => new(Latitude, Longitude);
}
