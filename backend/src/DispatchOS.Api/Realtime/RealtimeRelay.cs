using System.Collections.Concurrent;
using System.Text.Json;
using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Realtime;
using DispatchOS.Application.Realtime;
using Microsoft.AspNetCore.SignalR;
using Npgsql;

namespace DispatchOS.Api.Realtime;

/// <summary>
/// Bridges the durable event stream to SignalR. Each API replica runs its own relay and pushes to
/// its own connections, so no SignalR backplane is needed: PostgreSQL is the fan-out point.
/// <para>
/// Wake-up is via LISTEN/NOTIFY (sent transactionally at commit) with a polling fallback, so a
/// missed notification delays — but never loses — an event. Events are read strictly in sequence
/// order per organisation. Location updates are coalesced and pushed at most every
/// <see cref="LocationThrottle"/> per organisation.
/// </para>
/// </summary>
public sealed class RealtimeRelay(
    NpgsqlDataSource dataSource,
    IHubContext<OperationsHub> hub,
    ConnectionRegistry registry,
    TimeProvider clock,
    ILogger<RealtimeRelay> logger) : BackgroundService
{
    public static readonly TimeSpan LocationThrottle = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PollFallback = TimeSpan.FromSeconds(2);
    public const string HeartbeatMethod = "heartbeat";

    private readonly ConcurrentDictionary<Guid, long> _cursors = new();
    private readonly ConcurrentDictionary<Guid, byte> _dirtyEvents = new();
    private readonly ConcurrentDictionary<Guid, byte> _dirtyLocations = new();
    private readonly Dictionary<Guid, (DateTimeOffset PushedAt, DateTimeOffset Watermark)> _locationState = [];
    private DateTimeOffset _lastPoll = DateTimeOffset.MinValue;

    public bool Listening { get; private set; }
    public DateTimeOffset? LastNotificationAt { get; private set; }
    public long EventsPublished { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoff = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var conn = await dataSource.OpenConnectionAsync(stoppingToken);
                conn.Notification += OnNotification;
                await using (var cmd = new NpgsqlCommand(
                    $"LISTEN {RealtimeEventTypes.NotifyEventsChannel}; LISTEN {RealtimeEventTypes.NotifyLocationsChannel};", conn))
                    await cmd.ExecuteNonQueryAsync(stoppingToken);
                Listening = true;
                backoff = TimeSpan.FromSeconds(1);
                logger.LogInformation("Realtime relay listening for notifications");

                while (!stoppingToken.IsCancellationRequested)
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    wait.CancelAfter(TimeSpan.FromMilliseconds(250));
                    try { await conn.WaitAsync(wait.Token); }
                    catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
                    await PumpAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Listening = false;
                DispatchMetrics.WorkerFailures.Add(1, new KeyValuePair<string, object?>("worker", "realtime-relay"));
                logger.LogWarning(ex, "Realtime relay connection lost; reconnecting in {Delay}", backoff);
                try { await Task.Delay(backoff, clock, stoppingToken); } catch (OperationCanceledException) { break; }
                backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
            }
        }
        Listening = false;
    }

    private void OnNotification(object sender, NpgsqlNotificationEventArgs e)
    {
        LastNotificationAt = clock.GetUtcNow();
        if (!Guid.TryParse(e.Payload, out var org)) return;
        if (e.Channel == RealtimeEventTypes.NotifyEventsChannel) _dirtyEvents[org] = 1;
        else if (e.Channel == RealtimeEventTypes.NotifyLocationsChannel) _dirtyLocations[org] = 1;
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        var active = registry.ActiveOrganisations;
        foreach (var gone in _cursors.Keys.Except(active).ToList()) _cursors.TryRemove(gone, out _);

        var now = clock.GetUtcNow();
        var poll = now - _lastPoll >= PollFallback;
        if (poll) _lastPoll = now;

        foreach (var org in active)
        {
            if (poll || _dirtyEvents.TryRemove(org, out _)) await PublishEventsAsync(org, ct);
            if (_dirtyLocations.ContainsKey(org)) await PublishLocationsAsync(org, now, ct);
            // Heartbeat with the stream head lets idle clients detect events they never received.
            if (poll && _cursors.TryGetValue(org, out var head))
                await hub.Clients.Group(ConnectionRegistry.Group(org)).SendAsync(HeartbeatMethod, new { head, serverTime = now }, ct);
        }
    }

    private async Task PublishEventsAsync(Guid org, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        if (!_cursors.TryGetValue(org, out var cursor))
        {
            // First subscriber for this organisation: start from the current head (clients load a snapshot first).
            await using var head = new NpgsqlCommand("SELECT coalesce(max(last_sequence), 0) FROM organisation_event_streams WHERE organisation_id = @o", conn);
            head.Parameters.AddWithValue("o", org);
            cursor = (long)(await head.ExecuteScalarAsync(ct) ?? 0L);
            _cursors[org] = cursor;
            return;
        }

        while (true)
        {
            await using var cmd = new NpgsqlCommand("""
                SELECT event_id, sequence, type, occurred_at, correlation_id, payload::text
                FROM stream_events WHERE organisation_id = @o AND sequence > @c ORDER BY sequence LIMIT 200
                """, conn);
            cmd.Parameters.AddWithValue("o", org);
            cmd.Parameters.AddWithValue("c", cursor);
            var batch = new List<RealtimeEnvelope>();
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                while (await r.ReadAsync(ct))
                {
                    using var doc = JsonDocument.Parse(r.GetString(5));
                    batch.Add(new RealtimeEnvelope(r.GetGuid(0), r.GetInt64(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3),
                        r.GetString(4), doc.RootElement.Clone()));
                }
            }
            if (batch.Count == 0) return;

            foreach (var e in batch)
            {
                await hub.Clients.Group(ConnectionRegistry.Group(org)).SendAsync(RealtimeEventTypes.HubEventMethod, e, ct);
                DispatchMetrics.RealtimeRelayLag.Record((clock.GetUtcNow() - e.OccurredAt).TotalMilliseconds,
                    new KeyValuePair<string, object?>("type", e.Type));
            }
            cursor = batch[^1].Sequence;
            _cursors[org] = cursor;
            EventsPublished += batch.Count;
            if (batch.Count < 200) return;
        }
    }

    private async Task PublishLocationsAsync(Guid org, DateTimeOffset now, CancellationToken ct)
    {
        var (pushedAt, watermark) = _locationState.GetValueOrDefault(org, (DateTimeOffset.MinValue, DateTimeOffset.MinValue));
        if (now - pushedAt < LocationThrottle) return; // coalesce: try again on a later pump
        _dirtyLocations.TryRemove(org, out _);

        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT id, last_known_latitude, last_known_longitude, last_location_update
            FROM drivers WHERE organisation_id = @o AND last_location_update > @w AND last_known_latitude IS NOT NULL
            """, conn);
        cmd.Parameters.AddWithValue("o", org);
        cmd.Parameters.AddWithValue("w", watermark == DateTimeOffset.MinValue ? now.AddMinutes(-5) : watermark);
        var list = new List<DriverLocationDto>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                list.Add(new DriverLocationDto(r.GetGuid(0), r.GetDouble(1), r.GetDouble(2), r.GetFieldValue<DateTimeOffset>(3)));

        object? simulation = null;
        await using (var sim = new NpgsqlCommand("""
            SELECT id, tick, simulated_start, status, speed FROM simulation_runs
            WHERE organisation_id = @o AND status <> 'Stopped' LIMIT 1
            """, conn))
        {
            sim.Parameters.AddWithValue("o", org);
            await using var r = await sim.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var tick = r.GetInt64(1);
                simulation = new
                {
                    runId = r.GetGuid(0), tick, status = r.GetString(3), speed = r.GetInt32(4),
                    simulatedTime = r.GetFieldValue<DateTimeOffset>(2).AddSeconds(tick * Domain.Simulation.SimulationRun.SimulatedSecondsPerTick),
                };
            }
        }

        if (list.Count == 0 && simulation is null) return;
        var newWatermark = list.Count == 0 ? watermark : list.Max(l => l.Timestamp);
        _locationState[org] = (now, newWatermark);
        await hub.Clients.Group(ConnectionRegistry.Group(org)).SendAsync(RealtimeEventTypes.HubLocationsMethod,
            new { generatedAt = now, source = "simulation-or-device", locations = list, simulation }, ct);
    }
}
