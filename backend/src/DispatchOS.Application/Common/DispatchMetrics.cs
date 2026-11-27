using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace DispatchOS.Application.Common;

/// <summary>Custom OpenTelemetry instruments. Registered with the "DispatchOS" meter/source.</summary>
public static class DispatchMetrics
{
    public const string Name = "DispatchOS";

    public static readonly ActivitySource Activity = new(Name);
    private static readonly Meter Meter = new(Name, "1.0");

    public static readonly Counter<long> AssignmentConflicts =
        Meter.CreateCounter<long>("dispatchos.assignment.conflicts", description: "Assignments rejected due to concurrency or capacity conflicts");
    public static readonly Counter<long> AssignmentsCreated =
        Meter.CreateCounter<long>("dispatchos.assignment.created");
    public static readonly Histogram<double> DispatchDecisionDuration =
        Meter.CreateHistogram<double>("dispatchos.dispatch.decision.duration", "ms", "Time to score candidates for one order");
    public static readonly Counter<long> TransactionRetries =
        Meter.CreateCounter<long>("dispatchos.db.transaction.retries");
    public static readonly Counter<long> OutboxProcessed =
        Meter.CreateCounter<long>("dispatchos.outbox.processed");
    public static readonly Counter<long> OutboxFailures =
        Meter.CreateCounter<long>("dispatchos.outbox.failures", description: "Handler failures (including retries)");
    public static readonly Histogram<double> OutboxLag =
        Meter.CreateHistogram<double>("dispatchos.outbox.lag", "ms", "Time from commit to successful processing");
    public static readonly Histogram<double> RealtimeRelayLag =
        Meter.CreateHistogram<double>("dispatchos.realtime.relay.lag", "ms", "Time from event occurrence to SignalR publish");
    public static readonly Histogram<double> SimulationTickDuration =
        Meter.CreateHistogram<double>("dispatchos.simulation.tick.duration", "ms");
    public static readonly Counter<long> WorkerFailures =
        Meter.CreateCounter<long>("dispatchos.worker.failures");
    public static readonly UpDownCounter<long> SignalRConnections =
        Meter.CreateUpDownCounter<long>("dispatchos.signalr.connections");
}
