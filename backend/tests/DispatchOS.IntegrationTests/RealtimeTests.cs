using System.Collections.Concurrent;
using System.Text.Json;
using DispatchOS.Application.Features.Realtime;
using DispatchOS.Application.Realtime;
using DispatchOS.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchOS.IntegrationTests;

[Collection(ApiCollection.Name)]
public class RealtimeTests(DispatchApiFactory factory)
{
    private async Task<(HubConnection Hub, ConcurrentQueue<RealtimeEnvelope> Events)> ConnectAsync(ApiClient client)
    {
        var events = new ConcurrentQueue<RealtimeEnvelope>();
        var hub = new HubConnectionBuilder()
            .WithUrl("http://localhost/hubs/operations", o =>
            {
                o.Transports = HttpTransportType.LongPolling; // TestServer has no WebSocket support
                o.HttpMessageHandlerFactory = _ => new CookieHandler(client.Cookies) { InnerHandler = factory.Server.CreateHandler() };
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()))
            .Build();
        hub.On<RealtimeEnvelope>(RealtimeEventTypes.HubEventMethod, e => events.Enqueue(e));
        await hub.StartAsync();
        // Wait until the relay has registered a cursor for this organisation (first pump after connect).
        await Task.Delay(1500);
        return (hub, events);
    }

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(100);
    }

    [Fact]
    public async Task Events_reach_only_the_owning_organisation_in_sequence()
    {
        var mine = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var other = await ApiClient.LoginAsync(factory, Users.OtherOrgDispatcher);
        var (hubA, eventsA) = await ConnectAsync(mine);
        var (hubB, eventsB) = await ConnectAsync(other);
        try
        {
            var order = await Fleet.OrderAsync(mine);
            await WaitForAsync(() => eventsA.Any(e => e.Type == RealtimeEventTypes.OrderCreated && e.Payload.ToString().Contains(order.Id.ToString())));

            var created = Assert.Single(eventsA, e => e.Type == RealtimeEventTypes.OrderCreated && e.Payload.ToString().Contains(order.Id.ToString()));
            Assert.Equal(order.ReferenceNumber, created.Payload.GetProperty("order").GetProperty("referenceNumber").GetString());
            Assert.NotEqual(Guid.Empty, created.EventId);
            Assert.DoesNotContain(eventsB, e => e.Payload.ToString().Contains(order.Id.ToString()));

            // Sequences received by a client are strictly increasing and gap-free.
            var seqs = eventsA.Select(e => e.Sequence).ToList();
            Assert.Equal(seqs.OrderBy(s => s), seqs);
            Assert.Equal(seqs.Count, seqs.Distinct().Count());
            for (var i = 1; i < seqs.Count; i++) Assert.Equal(seqs[i - 1] + 1, seqs[i]);
        }
        finally
        {
            await hubA.DisposeAsync();
            await hubB.DisposeAsync();
        }
    }

    [Fact]
    public async Task Unauthenticated_clients_cannot_connect()
    {
        var http = ApiClient.Anonymous(factory, out var jar);
        var hub = new HubConnectionBuilder()
            .WithUrl("http://localhost/hubs/operations", o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => new CookieHandler(jar) { InnerHandler = factory.Server.CreateHandler() };
            }).Build();
        await Assert.ThrowsAnyAsync<Exception>(() => hub.StartAsync());
        http.Dispose();
    }

    [Fact]
    public async Task Snapshot_and_catch_up_let_a_reconnecting_client_recover_missed_events()
    {
        var client = await ApiClient.LoginAsync(factory, Users.Dispatcher);
        var snapshot = (await client.GetAsync<OperationsSnapshotDto>("/api/v1/realtime/snapshot")).Body!;

        // While "disconnected", three orders are created.
        var created = new List<OrderSummaryDto>();
        for (var i = 0; i < 3; i++) created.Add(await Fleet.OrderAsync(client));

        var page = (await client.GetAsync<EventPageDto>($"/api/v1/realtime/events?after={snapshot.Sequence}")).Body!;
        Assert.False(page.ResetRequired);
        Assert.Equal(snapshot.Sequence + 1, page.Events[0].Sequence);
        Assert.Equal(page.Head, page.Events[^1].Sequence);
        foreach (var o in created)
            Assert.Contains(page.Events, e => e.Type == RealtimeEventTypes.OrderCreated && e.Payload.ToString().Contains(o.Id.ToString()));

        // A position older than retained history asks the client to re-snapshot instead of silently skipping.
        await factory.WithDbAsync(client.OrganisationId, db =>
            Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.ExecuteSqlAsync(db.Database,
                $"DELETE FROM stream_events WHERE organisation_id = {client.OrganisationId} AND sequence <= {snapshot.Sequence + 1}"));
        var stale = (await client.GetAsync<EventPageDto>($"/api/v1/realtime/events?after={snapshot.Sequence}")).Body!;
        Assert.True(stale.ResetRequired);
        Assert.Empty(stale.Events);

        // The snapshot is consistent with its sequence: re-snapshotting includes the new orders.
        var fresh = (await client.GetAsync<OperationsSnapshotDto>("/api/v1/realtime/snapshot")).Body!;
        Assert.True(fresh.Sequence >= page.Head);
        foreach (var o in created) Assert.Contains(fresh.Orders, x => x.Id == o.Id);
    }
}
