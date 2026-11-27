using System.Data;
using System.Text.Json;
using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Orders;
using DispatchOS.Domain.Simulation;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Features.Realtime;

public sealed record SimulationStatusDto(Guid RunId, ScenarioKind Scenario, SimulationStatus Status, int Speed, long Tick,
    DateTimeOffset SimulatedTime, int Seed, DateTimeOffset StartedAt, string? LeaseOwner, JsonElement Stats)
{
    public static SimulationStatusDto From(SimulationRun r)
    {
        using var doc = JsonDocument.Parse(r.EngineState);
        var stats = doc.RootElement.TryGetProperty("stats", out var s) ? s.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
        return new(r.Id, r.Scenario, r.Status, r.Speed, r.Tick, r.SimulatedTime, r.Seed, r.StartedAt, r.LeaseOwner, stats);
    }
}

/// <summary>
/// The authoritative state a client starts from. <see cref="Sequence"/> is the stream position the
/// snapshot reflects: events with sequence ≤ this value are already included and must be ignored.
/// </summary>
public sealed record OperationsSnapshotDto(
    long Sequence,
    DateTimeOffset ServerTime,
    IReadOnlyList<OrderSummaryDto> Orders,
    IReadOnlyList<DriverSummaryDto> Drivers,
    IReadOnlyList<AlertDto> OpenAlerts,
    SimulationStatusDto? Simulation);

public sealed record EventPageDto(long Head, bool ResetRequired, IReadOnlyList<RealtimeEnvelope> Events);

public sealed class RealtimeService(DispatchDbContext db, RequestContext context, TimeProvider clock)
{
    public const int MaxCatchUp = 1000;
    private static readonly TimeSpan RecentlyCompleted = TimeSpan.FromHours(6);

    /// <summary>
    /// Reads orders, drivers, alerts and the stream head in a single REPEATABLE READ snapshot, so the
    /// returned sequence exactly matches the state returned (events commit atomically with state).
    /// </summary>
    public async Task<OperationsSnapshotDto> SnapshotAsync(CancellationToken ct)
    {
        var org = context.RequiredOrganisationId;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);

        var sequence = await db.EventStreams.AsNoTracking().Where(s => s.OrganisationId == org)
            .Select(s => (long?)s.LastSequence).SingleOrDefaultAsync(ct) ?? 0;
        var now = clock.GetUtcNow();
        var completedSince = now - RecentlyCompleted;
        var terminal = new[] { OrderStatus.Delivered, OrderStatus.Cancelled, OrderStatus.Failed };

        var open = await db.Orders.AsNoTracking().Where(o => !terminal.Contains(o.Status))
            .OrderBy(o => o.DeliverBy).Take(1500).ToListAsync(ct);
        var recent = await db.Orders.AsNoTracking()
            .Where(o => terminal.Contains(o.Status) && o.UpdatedAt >= completedSince)
            .OrderByDescending(o => o.UpdatedAt).Take(500).ToListAsync(ct);
        var drivers = await db.Drivers.AsNoTracking().OrderBy(d => d.CallSign).ToListAsync(ct);
        var alerts = await db.Alerts.AsNoTracking().Where(a => a.AcknowledgedAt == null)
            .OrderByDescending(a => a.CreatedAt).Take(100).ToListAsync(ct);
        var run = await db.SimulationRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(ct);

        await tx.CommitAsync(ct);
        return new OperationsSnapshotDto(sequence, now,
            open.Concat(recent).Select(OrderSummaryDto.From).ToList(),
            drivers.Select(DriverSummaryDto.From).ToList(),
            alerts.Select(AlertDto.From).ToList(),
            run is null ? null : SimulationStatusDto.From(run));
    }

    /// <summary>Events after a client's last seen sequence, for gap recovery after reconnecting.</summary>
    public async Task<EventPageDto> EventsAfterAsync(long after, int? limit, CancellationToken ct)
    {
        var org = context.RequiredOrganisationId;
        var take = Math.Clamp(limit ?? 500, 1, MaxCatchUp);
        var head = await db.EventStreams.AsNoTracking().Where(s => s.OrganisationId == org)
            .Select(s => (long?)s.LastSequence).SingleOrDefaultAsync(ct) ?? 0;
        if (after >= head) return new EventPageDto(head, false, []);

        var events = await db.StreamEvents.AsNoTracking().Where(e => e.Sequence > after)
            .OrderBy(e => e.Sequence).Take(take).ToListAsync(ct);
        // Pruned history or a gap larger than one page: tell the client to re-snapshot.
        var reset = events.Count == 0 || events[0].Sequence != after + 1 || (head - after) > take;
        return new EventPageDto(head, reset, reset ? [] : events.Select(ToEnvelope).ToList());
    }

    public static RealtimeEnvelope ToEnvelope(Persistence.Records.StreamEvent e)
    {
        using var doc = JsonDocument.Parse(e.Payload);
        return new RealtimeEnvelope(e.EventId, e.Sequence, e.Type, e.OccurredAt, e.CorrelationId, doc.RootElement.Clone());
    }
}
