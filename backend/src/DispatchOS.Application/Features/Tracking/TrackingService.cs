using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Features.Tracking;

public sealed record LocationReport(Guid DriverId, double Latitude, double Longitude, DateTimeOffset Timestamp);

public sealed record ReportLocationsRequest(IReadOnlyList<LocationReport> Locations);

public sealed record TrackingPointDto(double Latitude, double Longitude, DateTimeOffset Timestamp, string Source);

public static class TrackingSources
{
    public const string Simulation = "simulation";
    public const string Device = "device";
}

/// <summary>
/// Driver location ingestion. Location updates are high-frequency and latest-wins, so they bypass
/// the change tracker and do not bump the driver's concurrency version (a moving driver must not
/// cause a dispatcher's edit to conflict). Out-of-order reports are ignored by a timestamp guard.
/// </summary>
public sealed class TrackingService(DispatchDbContext db, RequestContext context, TimeProvider clock)
{
    public const int MaxBatch = 500;

    public async Task<int> ReportAsync(IReadOnlyList<LocationReport> reports, string source, bool persistHistory, CancellationToken ct)
    {
        if (reports.Count == 0) return 0;
        if (reports.Count > MaxBatch)
            throw new DomainException("tracking.batch_too_large", $"At most {MaxBatch} locations per request.");
        var now = clock.GetUtcNow();
        if (reports.Any(r => r.Timestamp > now.AddMinutes(1)))
            throw new DomainException("tracking.future_timestamp", "Location timestamps cannot be in the future.");
        if (reports.Any(r => r.Latitude is < -90 or > 90 || r.Longitude is < -180 or > 180))
            throw new DomainException("tracking.invalid_coordinates", "Coordinates are out of range.");

        // Latest report per driver only.
        var latest = reports.GroupBy(r => r.DriverId).Select(g => g.MaxBy(r => r.Timestamp)!).ToList();
        var org = context.RequiredOrganisationId;
        var ids = latest.Select(r => r.DriverId).ToArray();
        var lats = latest.Select(r => r.Latitude).ToArray();
        var lngs = latest.Select(r => r.Longitude).ToArray();
        var ts = latest.Select(r => r.Timestamp).ToArray();

        var updated = await db.Database.ExecuteSqlAsync($"""
            UPDATE drivers AS d
            SET last_known_latitude = v.lat, last_known_longitude = v.lng, last_location_update = v.ts
            FROM unnest({ids}::uuid[], {lats}::float8[], {lngs}::float8[], {ts}::timestamptz[]) AS v(id, lat, lng, ts)
            WHERE d.id = v.id AND d.organisation_id = {org}
              AND (d.last_location_update IS NULL OR d.last_location_update < v.ts)
            """, ct);

        if (persistHistory)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO tracking_events (organisation_id, driver_id, latitude, longitude, timestamp, source)
                SELECT {org}, v.id, v.lat, v.lng, v.ts, {source}
                FROM unnest({ids}::uuid[], {lats}::float8[], {lngs}::float8[], {ts}::timestamptz[]) AS v(id, lat, lng, ts)
                WHERE EXISTS (SELECT 1 FROM drivers d WHERE d.id = v.id AND d.organisation_id = {org})
                """, ct);
        }

        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_notify({RealtimeEventTypes.NotifyLocationsChannel}, {org.ToString()})", ct);
        return updated;
    }

    public async Task<IReadOnlyList<TrackingPointDto>> HistoryAsync(Guid driverId, DateTimeOffset? from, DateTimeOffset? to,
        int? limit, CancellationToken ct)
    {
        if (!await db.Drivers.AnyAsync(d => d.Id == driverId, ct)) throw DomainException.NotFound("driver", driverId);
        var start = from ?? clock.GetUtcNow().AddHours(-2);
        var end = to ?? clock.GetUtcNow().AddMinutes(1);
        var take = Math.Clamp(limit ?? 500, 1, 2000);
        var points = await db.TrackingEvents.AsNoTracking()
            .Where(t => t.DriverId == driverId && t.Timestamp >= start && t.Timestamp <= end)
            .OrderByDescending(t => t.Timestamp).Take(take)
            .Select(t => new TrackingPointDto(t.Latitude, t.Longitude, t.Timestamp, t.Source))
            .ToListAsync(ct);
        points.Reverse();
        return points;
    }
}
