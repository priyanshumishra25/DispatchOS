using System.Data.Common;
using System.Text.RegularExpressions;
using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace DispatchOS.Application.Features.Analytics;

public sealed record OverviewDto(
    DateTimeOffset AsOf, int WindowHours,
    int ActiveDeliveries, int PendingOrders, int DeliveriesAtRisk,
    int AvailableDrivers, int OnDutyDrivers, int TotalDrivers,
    int DeliveredInWindow, int FailedInWindow, double? OnTimeRate, double? AverageFulfilmentMinutes,
    int OpenAlerts, int CriticalAlerts);

public sealed record TrendPointDto(DateTimeOffset Bucket, int Created, int Delivered, int OnTime, int Failed,
    double? AverageFulfilmentMinutes, double? OnTimeRate);

public sealed record TrendsDto(DateTimeOffset From, DateTimeOffset To, string Bucket, string TimeZone, IReadOnlyList<TrendPointDto> Points);

public sealed record StatusCountDto(string Status, int Count);

public sealed record DriverUtilisationDto(Guid DriverId, string CallSign, string Name, string Availability,
    double BusySeconds, double Utilisation, int Assignments, int Delivered, int Failed);

public sealed record UtilisationDto(DateTimeOffset From, DateTimeOffset To, string Definition,
    double FleetUtilisation, IReadOnlyList<DriverUtilisationDto> Drivers);

/// <summary>
/// Operational analytics computed directly from persisted orders, assignments and audit events.
/// Raw SQL is used where PostgreSQL features (FILTER, generate_series, range_agg) make the query
/// clearer and faster than LINQ. Every query is explicitly scoped by organisation.
/// </summary>
public sealed partial class AnalyticsService(DispatchDbContext db, RequestContext context, TimeProvider clock)
{
    private const string ActiveStatuses = "'Assigned','EnRouteToPickup','PickedUp','InTransit'";

    /// <summary>On time: simulated orders against their simulated deadline, real orders against wall-clock.</summary>
    private const string OnTimeSql =
        "(CASE WHEN o.simulated_delivered_at IS NOT NULL THEN o.simulated_delivered_at <= o.simulated_deliver_by ELSE o.delivered_at <= o.deliver_by END)";

    private const string FulfilmentMinutesSql =
        "(extract(epoch FROM coalesce(o.simulated_delivered_at - o.simulated_created_at, o.delivered_at - o.created_at)) / 60.0)";

    /// <summary>At risk: flagged late, or due within 15 minutes on the relevant clock (requires join to simulation_runs r).</summary>
    private const string AtRiskSql =
        "(o.is_delayed OR (o.simulated_deliver_by IS NULL AND o.deliver_by <= @risk) OR " +
        "(o.simulated_deliver_by IS NOT NULL AND r.id IS NOT NULL AND o.simulated_deliver_by <= r.simulated_start + make_interval(secs => r.tick * 20) + interval '15 minutes'))";

    public async Task<OverviewDto> OverviewAsync(int? windowHours, CancellationToken ct)
    {
        var hours = Math.Clamp(windowHours ?? 24, 1, 24 * 31);
        var now = clock.GetUtcNow();
        var since = now.AddHours(-hours);
        var riskCutoff = now.Add(Orders.OrderService.AtRiskWindow);
        var org = context.RequiredOrganisationId;

        // Simulated orders are measured on the simulation clock (see docs/simulation.md); real orders on wall-clock time.
        var o = await QuerySingleAsync($"""
            SELECT
              count(*) FILTER (WHERE o.status IN ({ActiveStatuses})),
              count(*) FILTER (WHERE o.status = 'Pending'),
              count(*) FILTER (WHERE o.status IN ('Pending',{ActiveStatuses}) AND {AtRiskSql}),
              count(*) FILTER (WHERE o.delivered_at >= @since),
              count(*) FILTER (WHERE o.delivered_at >= @since AND {OnTimeSql}),
              avg({FulfilmentMinutesSql}) FILTER (WHERE o.delivered_at >= @since)
            FROM orders o
            LEFT JOIN simulation_runs r ON r.id = o.simulation_run_id
            WHERE o.organisation_id = @org
            """, r => (Int(r, 0), Int(r, 1), Int(r, 2), Int(r, 3), Int(r, 4), Dbl(r, 5)), ct,
            P("org", org), P("since", since), P("risk", riskCutoff));

        var failed = await QuerySingleAsync("""
            SELECT count(*) FROM audit_events a JOIN orders o ON o.id = a.aggregate_id
            WHERE a.organisation_id = @org AND a.action = 'order.failed' AND a.occurred_at >= @since
            """, r => Int(r, 0), ct, P("org", org), P("since", since));

        var d = await QuerySingleAsync("""
            SELECT count(*) FILTER (WHERE availability_status = 'Available'),
                   count(*) FILTER (WHERE availability_status IN ('Available','Assigned','OnDelivery')),
                   count(*)
            FROM drivers WHERE organisation_id = @org
            """, r => (Int(r, 0), Int(r, 1), Int(r, 2)), ct, P("org", org));

        var a = await QuerySingleAsync("""
            SELECT count(*), count(*) FILTER (WHERE severity = 'Critical')
            FROM operational_alerts WHERE organisation_id = @org AND acknowledged_at IS NULL
            """, r => (Int(r, 0), Int(r, 1)), ct, P("org", org));

        return new OverviewDto(now, hours, o.Item1, o.Item2, o.Item3, d.Item1, d.Item2, d.Item3,
            o.Item4, failed, o.Item4 == 0 ? null : Math.Round((double)o.Item5 / o.Item4, 4),
            o.Item6 is null ? null : Math.Round(o.Item6.Value, 1), a.Item1, a.Item2);
    }

    public async Task<TrendsDto> TrendsAsync(DateTimeOffset? from, DateTimeOffset? to, string? bucket, string? timeZone, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var end = to ?? now;
        var start = from ?? end.AddHours(-24);
        var unit = bucket?.ToLowerInvariant() switch { "day" => "day", "minute" => "minute", _ => "hour" };
        var tz = timeZone ?? "Australia/Sydney";
        if (!TimeZonePattern().IsMatch(tz)) throw new DomainException("analytics.invalid_timezone", "Invalid time zone.");
        if (end <= start) throw new DomainException("analytics.invalid_range", "'to' must be after 'from'.");
        var maxBuckets = (end - start).TotalSeconds / unit switch { "day" => 86400, "hour" => 3600, _ => 60 };
        if (maxBuckets > 750) throw new DomainException("analytics.range_too_large", "The range has too many buckets; use a coarser bucket.");

        var org = context.RequiredOrganisationId;
        var points = await QueryAsync($"""
            WITH buckets AS (
              SELECT generate_series(date_trunc('{unit}', @from AT TIME ZONE @tz), date_trunc('{unit}', @to AT TIME ZONE @tz), interval '1 {unit}') AS b
            ),
            created AS (
              SELECT date_trunc('{unit}', created_at AT TIME ZONE @tz) AS b, count(*) AS c
              FROM orders WHERE organisation_id = @org AND created_at >= @from AND created_at < @to GROUP BY 1
            ),
            delivered AS (
              SELECT date_trunc('{unit}', o.delivered_at AT TIME ZONE @tz) AS b, count(*) AS c,
                     count(*) FILTER (WHERE {OnTimeSql}) AS on_time,
                     avg({FulfilmentMinutesSql}) AS avg_min
              FROM orders o WHERE o.organisation_id = @org AND o.delivered_at >= @from AND o.delivered_at < @to GROUP BY 1
            ),
            failed AS (
              SELECT date_trunc('{unit}', a.occurred_at AT TIME ZONE @tz) AS b, count(*) AS c
              FROM audit_events a JOIN orders o ON o.id = a.aggregate_id
              WHERE a.organisation_id = @org AND a.action = 'order.failed'
                AND a.occurred_at >= @from AND a.occurred_at < @to GROUP BY 1
            )
            SELECT buckets.b AT TIME ZONE @tz, coalesce(created.c, 0), coalesce(delivered.c, 0),
                   coalesce(delivered.on_time, 0), coalesce(failed.c, 0), delivered.avg_min
            FROM buckets
            LEFT JOIN created ON created.b = buckets.b
            LEFT JOIN delivered ON delivered.b = buckets.b
            LEFT JOIN failed ON failed.b = buckets.b
            ORDER BY buckets.b
            """, r =>
            {
                var delivered = Int(r, 2);
                var onTime = Int(r, 3);
                var avg = Dbl(r, 5);
                return new TrendPointDto(r.GetFieldValue<DateTimeOffset>(0), Int(r, 1), delivered, onTime, Int(r, 4),
                    avg is null ? null : Math.Round(avg.Value, 1),
                    delivered == 0 ? null : Math.Round((double)onTime / delivered, 4));
            }, ct, P("org", org), P("from", start), P("to", end), P("tz", tz));

        return new TrendsDto(start, end, unit, tz, points);
    }

    public async Task<IReadOnlyList<StatusCountDto>> OrdersByStatusAsync(DateTimeOffset? createdFrom, CancellationToken ct)
    {
        var org = context.RequiredOrganisationId;
        var since = createdFrom ?? DateTimeOffset.UnixEpoch;
        return await QueryAsync("""
            SELECT status, count(*) FROM orders WHERE organisation_id = @org AND created_at >= @since
            GROUP BY status ORDER BY count(*) DESC
            """, r => new StatusCountDto(r.GetString(0), Int(r, 1)), ct, P("org", org), P("since", since));
    }

    public async Task<UtilisationDto> UtilisationAsync(DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var end = to is { } t && t < now ? t : now;
        var start = from ?? end.AddHours(-24);
        if (end <= start) throw new DomainException("analytics.invalid_range", "'to' must be after 'from'.");
        var windowSeconds = (end - start).TotalSeconds;
        var org = context.RequiredOrganisationId;

        var rows = await QueryAsync("""
            WITH spans AS (
              SELECT a.driver_id,
                     range_agg(tstzrange(greatest(a.assigned_at, @from), least(coalesce(a.released_at, @now), @to))) AS busy,
                     count(*) AS assignments,
                     count(*) FILTER (WHERE a.status = 'Completed') AS delivered,
                     count(*) FILTER (WHERE a.status = 'Failed') AS failed
              FROM assignments a
              WHERE a.organisation_id = @org AND a.assigned_at < @to AND coalesce(a.released_at, @now) > @from
              GROUP BY a.driver_id
            )
            SELECT d.id, d.call_sign, d.name, d.availability_status,
                   coalesce((SELECT sum(extract(epoch FROM upper(r) - lower(r))) FROM unnest(s.busy) AS r), 0),
                   coalesce(s.assignments, 0), coalesce(s.delivered, 0), coalesce(s.failed, 0),
                   extract(epoch FROM @to - greatest(@from, d.created_at))
            FROM drivers d LEFT JOIN spans s ON s.driver_id = d.id
            WHERE d.organisation_id = @org AND d.created_at < @to
            ORDER BY d.call_sign
            """, r =>
            {
                var busy = Dbl(r, 4) ?? 0;
                var window = Math.Max(1, Dbl(r, 8) ?? windowSeconds); // drivers created mid-window are measured from creation
                return new DriverUtilisationDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3),
                    Math.Round(busy, 0), Math.Round(Math.Min(1, busy / window), 4), Int(r, 5), Int(r, 6), Int(r, 7));
            }, ct, P("org", org), P("from", start), P("to", end), P("now", now));

        var fleet = rows.Count == 0 ? 0 : Math.Round(rows.Average(x => x.Utilisation), 4);
        return new UtilisationDto(start, end,
            "Share of the window (from the driver's creation, if later) during which the driver held at least one active assignment; overlaps merged.",
            fleet, rows);
    }

    // --- minimal ADO.NET helpers (explicit column ordinals; no naming-convention ambiguity) ---

    private static NpgsqlParameter P(string name, object value) => new(name, value);
    private static int Int(DbDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i));
    private static double? Dbl(DbDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToDouble(r.GetValue(i));

    private async Task<List<T>> QueryAsync<T>(string sql, Func<DbDataReader, T> map, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        var conn = db.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) await conn.OpenAsync(ct);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            cmd.Parameters.AddRange(ps);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var list = new List<T>();
            while (await reader.ReadAsync(ct)) list.Add(map(reader));
            return list;
        }
        finally
        {
            if (opened) await conn.CloseAsync();
        }
    }

    private async Task<T> QuerySingleAsync<T>(string sql, Func<DbDataReader, T> map, CancellationToken ct, params NpgsqlParameter[] ps) =>
        (await QueryAsync(sql, map, ct, ps)).Single();

    [GeneratedRegex("^[A-Za-z_]+(/[A-Za-z_+-]+)*$")]
    private static partial Regex TimeZonePattern();
}
