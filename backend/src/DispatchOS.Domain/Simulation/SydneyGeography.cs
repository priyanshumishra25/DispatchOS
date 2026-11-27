using DispatchOS.Domain.Geo;

namespace DispatchOS.Domain.Simulation;

/// <summary>
/// Operational zones for the default Sydney simulation. Centres sit on land and radii are kept
/// small enough that generated points stay out of the harbour and ocean for these suburbs.
/// Straight-line movement between zones can still cross water (e.g. North Shore ↔ CBD);
/// the UI labels paths as straight-line, not road routes.
/// </summary>
public sealed record Zone(string Name, GeoPoint Centre, double RadiusKm, IReadOnlyList<string> Streets, IReadOnlyList<string> Neighbours);

public static class SydneyGeography
{
    /// <summary>Simulation bounding box (lat/lng) — all generated points must fall inside.</summary>
    public const double MinLat = -34.05, MaxLat = -33.70, MinLng = 150.85, MaxLng = 151.30;

    public static readonly IReadOnlyList<Zone> Zones =
    [
        new("Sydney CBD", new GeoPoint(-33.8735, 151.2070), 0.9, ["George St", "Pitt St", "Kent St", "Clarence St", "Elizabeth St", "York St"], ["Surry Hills", "Pyrmont", "Newtown"]),
        new("Surry Hills", new GeoPoint(-33.8860, 151.2110), 0.8, ["Crown St", "Bourke St", "Riley St", "Foveaux St", "Cleveland St"], ["Sydney CBD", "Bondi Junction", "Mascot"]),
        new("Pyrmont", new GeoPoint(-33.8720, 151.1940), 0.5, ["Harris St", "Union St", "Miller St", "Pyrmont St"], ["Sydney CBD", "Newtown"]),
        new("Newtown", new GeoPoint(-33.8975, 151.1790), 0.9, ["King St", "Enmore Rd", "Australia St", "Wilson St"], ["Surry Hills", "Pyrmont", "Mascot"]),
        new("Bondi Junction", new GeoPoint(-33.8925, 151.2470), 0.7, ["Oxford St", "Bronte Rd", "Spring St", "Grafton St"], ["Surry Hills"]),
        new("Mascot", new GeoPoint(-33.9230, 151.1900), 1.0, ["Botany Rd", "Coward St", "O'Riordan St", "Gardeners Rd"], ["Newtown", "Surry Hills"]),
        new("Chatswood", new GeoPoint(-33.7965, 151.1820), 0.9, ["Victoria Ave", "Archer St", "Help St", "Anderson St"], ["North Sydney", "Macquarie Park"]),
        new("North Sydney", new GeoPoint(-33.8390, 151.2070), 0.6, ["Miller St", "Walker St", "Berry St", "Pacific Hwy"], ["Chatswood", "Sydney CBD"]),
        new("Macquarie Park", new GeoPoint(-33.7770, 151.1230), 1.1, ["Waterloo Rd", "Talavera Rd", "Lane Cove Rd", "Khartoum Rd"], ["Chatswood", "Parramatta"]),
        new("Parramatta", new GeoPoint(-33.8160, 151.0030), 1.2, ["Church St", "George St", "Macquarie St", "Phillip St", "Smith St"], ["Macquarie Park", "Strathfield"]),
        new("Strathfield", new GeoPoint(-33.8740, 151.0930), 0.9, ["The Boulevarde", "Albert Rd", "Homebush Rd", "Redmyre Rd"], ["Parramatta", "Newtown"]),
    ];

    public static GeoPoint RandomPoint(Zone zone, Pcg32 rng)
    {
        // Uniform in a disc: r = R·sqrt(u). One degree of latitude ≈ 111.32 km.
        var r = zone.RadiusKm * Math.Sqrt(rng.NextDouble());
        var theta = rng.NextDouble() * 2 * Math.PI;
        var dLat = r * Math.Cos(theta) / 111.32;
        var dLng = r * Math.Sin(theta) / (111.32 * Math.Cos(zone.Centre.Latitude * Math.PI / 180));
        var lat = Math.Clamp(Math.Round(zone.Centre.Latitude + dLat, 6), MinLat, MaxLat);
        var lng = Math.Clamp(Math.Round(zone.Centre.Longitude + dLng, 6), MinLng, MaxLng);
        return new GeoPoint(lat, lng);
    }

    public static string RandomAddress(Zone zone, Pcg32 rng) =>
        $"{rng.Next(1, 400)} {rng.Pick(zone.Streets)}, {zone.Name} NSW";

    public static bool InBounds(GeoPoint p) =>
        p.Latitude is >= MinLat and <= MaxLat && p.Longitude is >= MinLng and <= MaxLng;

    public static Zone ByName(string name) => Zones.First(z => z.Name == name);
}
