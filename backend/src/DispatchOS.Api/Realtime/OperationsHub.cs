using System.Collections.Concurrent;
using System.Security.Claims;
using DispatchOS.Application.Common;
using DispatchOS.Application.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace DispatchOS.Api.Realtime;

/// <summary>Counts live SignalR connections per organisation so the relay only tails active tenants.</summary>
public sealed class ConnectionRegistry
{
    private readonly ConcurrentDictionary<Guid, int> _counts = new();

    public IReadOnlyCollection<Guid> ActiveOrganisations => _counts.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();
    public int Total => _counts.Values.Sum();

    public void Add(Guid org) => _counts.AddOrUpdate(org, 1, (_, c) => c + 1);

    public void Remove(Guid org)
    {
        _counts.AddOrUpdate(org, 0, (_, c) => Math.Max(0, c - 1));
        if (_counts.TryGetValue(org, out var c) && c == 0) _counts.TryRemove(new KeyValuePair<Guid, int>(org, 0));
    }

    public static string Group(Guid org) => $"org:{org:N}";
}

/// <summary>
/// Server→client only. A connection is placed in its organisation's group based on the
/// authenticated cookie's claim; clients cannot choose or join other groups, so tenant data is
/// never broadcast across organisations.
/// </summary>
[Authorize(Policy = Policies.CanView)]
public sealed class OperationsHub(ConnectionRegistry registry, ILogger<OperationsHub> logger) : Hub
{
    public const string Path = "/hubs/operations";

    public override async Task OnConnectedAsync()
    {
        var org = Organisation();
        await Groups.AddToGroupAsync(Context.ConnectionId, ConnectionRegistry.Group(org));
        registry.Add(org);
        DispatchMetrics.SignalRConnections.Add(1);
        logger.LogDebug("SignalR connection {Connection} joined organisation {Org}", Context.ConnectionId, org);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Remove(Organisation());
        DispatchMetrics.SignalRConnections.Add(-1);
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>Lightweight liveness probe for clients (round-trip latency display).</summary>
    public DateTimeOffset Ping() => DateTimeOffset.UtcNow;

    private Guid Organisation() =>
        Guid.TryParse(Context.User?.FindFirstValue(DispatchClaims.OrganisationId), out var org)
            ? org
            : throw new HubException("No organisation on the connection.");
}
