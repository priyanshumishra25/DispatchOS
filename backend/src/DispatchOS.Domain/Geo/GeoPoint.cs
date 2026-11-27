namespace DispatchOS.Domain.Geo;

/// <summary>A WGS-84 coordinate.</summary>
public readonly record struct GeoPoint
{
    public GeoPoint(double latitude, double longitude)
    {
        if (double.IsNaN(latitude) || latitude is < -90 or > 90)
            throw new ArgumentOutOfRangeException(nameof(latitude), latitude, "Latitude must be within [-90, 90].");
        if (double.IsNaN(longitude) || longitude is < -180 or > 180)
            throw new ArgumentOutOfRangeException(nameof(longitude), longitude, "Longitude must be within [-180, 180].");
        Latitude = latitude;
        Longitude = longitude;
    }

    public double Latitude { get; }
    public double Longitude { get; }

    public override string ToString() => $"{Latitude:F5},{Longitude:F5}";
}

public static class GeoMath
{
    private const double EarthRadiusKm = 6371.0088; // IUGG mean radius

    /// <summary>
    /// Great-circle (straight-line) distance in kilometres. This is NOT road distance:
    /// it is a lower bound used for ranking candidates, never presented as a route length.
    /// </summary>
    public static double HaversineKm(GeoPoint a, GeoPoint b)
    {
        var dLat = ToRadians(b.Latitude - a.Latitude);
        var dLon = ToRadians(b.Longitude - a.Longitude);
        var lat1 = ToRadians(a.Latitude);
        var lat2 = ToRadians(b.Latitude);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>
    /// Moves from <paramref name="from"/> towards <paramref name="to"/> by at most <paramref name="km"/>
    /// using linear interpolation (adequate at city scale). Returns the target when within reach.
    /// </summary>
    public static GeoPoint StepTowards(GeoPoint from, GeoPoint to, double km)
    {
        var remaining = HaversineKm(from, to);
        if (remaining <= km || remaining < 1e-9) return to;
        var f = km / remaining;
        return new GeoPoint(
            from.Latitude + (to.Latitude - from.Latitude) * f,
            from.Longitude + (to.Longitude - from.Longitude) * f);
    }

    private static double ToRadians(double degrees) => degrees * Math.PI / 180.0;
}

/// <summary>
/// Explicit, documented travel-time assumptions for simulated estimates.
/// Road distance is approximated as straight-line distance × <see cref="RoadDetourFactor"/>,
/// at an average urban speed of <see cref="AverageUrbanSpeedKmh"/>. These are modelling
/// assumptions, not measurements.
/// </summary>
public static class TravelEstimator
{
    public const double RoadDetourFactor = 1.35;
    public const double AverageUrbanSpeedKmh = 28.0;

    public static double EstimatedRoadKm(double straightLineKm) => straightLineKm * RoadDetourFactor;

    public static TimeSpan EstimateTravelTime(double straightLineKm) =>
        TimeSpan.FromHours(EstimatedRoadKm(straightLineKm) / AverageUrbanSpeedKmh);
}
