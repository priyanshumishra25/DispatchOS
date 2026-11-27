using System.Diagnostics;
using System.Text.Json;
using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Persistence.Records;
using DispatchOS.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DispatchOS.Application.Background;

/// <summary>A durable side effect of a domain event. Must be safe to run more than once.</summary>
public interface IOutboxHandler
{
    string Name { get; }
    bool CanHandle(IDomainEvent e);

    /// <summary>Runs inside a transaction; changes are saved by the processor together with the dedup record.</summary>
    Task HandleAsync(IDomainEvent e, Guid messageId, CancellationToken ct);
}

/// <summary>
/// Processes the transactional outbox. Safe across replicas: messages are claimed with
/// <c>FOR UPDATE SKIP LOCKED</c> and a time-bounded lock, each handler's work is recorded in
/// <c>processed_messages</c> in the same transaction (so a redelivered message is not reapplied),
/// failures back off exponentially, and messages are parked (<c>failed_at</c>) after the maximum
/// number of attempts so they can be inspected.
/// </summary>
public sealed class OutboxProcessor(
    IServiceScopeFactory scopes,
    WorkerIdentity identity,
    IOptions<WorkerOptions> options,
    TimeProvider clock,
    ILogger<OutboxProcessor> logger) : BackgroundService
{
    private static readonly TimeSpan LockDuration = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Outbox processor started as {Worker}", identity.Id);
        while (!stoppingToken.IsCancellationRequested)
        {
            var processed = 0;
            try
            {
                processed = await ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                DispatchMetrics.WorkerFailures.Add(1, new KeyValuePair<string, object?>("worker", "outbox"));
                logger.LogError(ex, "Outbox batch failed");
            }
            if (processed == 0)
            {
                try { await Task.Delay(options.Value.OutboxPollInterval, clock, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
        logger.LogInformation("Outbox processor stopped");
    }

    /// <summary>Claims and processes one batch. Returns the number of messages handled.</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        List<Guid> claimed;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
            var lockSeconds = LockDuration.TotalSeconds;
            claimed = await db.Database.SqlQuery<Guid>($"""
                UPDATE outbox_messages SET locked_by = {identity.Id}, locked_until = now() + make_interval(secs => {lockSeconds})
                WHERE id IN (
                  SELECT id FROM outbox_messages
                  WHERE processed_at IS NULL AND failed_at IS NULL AND available_at <= now()
                    AND (locked_until IS NULL OR locked_until < now())
                  ORDER BY available_at
                  LIMIT {options.Value.OutboxBatchSize}
                  FOR UPDATE SKIP LOCKED)
                RETURNING id AS "Value"
                """).ToListAsync(ct);
        }

        foreach (var id in claimed)
        {
            ct.ThrowIfCancellationRequested();
            await ProcessOneAsync(id, ct);
        }
        return claimed.Count;
    }

    private async Task ProcessOneAsync(Guid messageId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
        var context = scope.ServiceProvider.GetRequiredService<RequestContext>();
        var handlers = scope.ServiceProvider.GetServices<IOutboxHandler>().ToList();

        var message = await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == messageId, ct);
        context.SetSystem(message.OrganisationId, "system:outbox");
        context.CorrelationId = message.CorrelationId;
        using var activity = DispatchMetrics.Activity.StartActivity("outbox.process");
        activity?.SetTag("outbox.type", message.Type);
        activity?.SetTag("correlation.id", message.CorrelationId);
        using var logScope = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = message.CorrelationId, ["OutboxMessageId"] = messageId });

        try
        {
            var domainEvent = Deserialize(message);
            foreach (var handler in handlers.Where(h => domainEvent is not null && h.CanHandle(domainEvent)))
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var done = await db.ProcessedMessages.AnyAsync(p => p.MessageId == messageId && p.Handler == handler.Name, ct);
                if (!done)
                {
                    await handler.HandleAsync(domainEvent!, messageId, ct);
                    db.ProcessedMessages.Add(new ProcessedMessage { MessageId = messageId, Handler = handler.Name, ProcessedAt = clock.GetUtcNow() });
                    await db.SaveChangesAsync(ct);
                }
                await tx.CommitAsync(ct);
                db.ChangeTracker.Clear();
            }

            await db.Database.ExecuteSqlAsync($"""
                UPDATE outbox_messages SET processed_at = now(), locked_by = NULL, locked_until = NULL, attempts = attempts + 1
                WHERE id = {messageId} AND locked_by = {identity.Id}
                """, ct);
            DispatchMetrics.OutboxProcessed.Add(1, new KeyValuePair<string, object?>("type", message.Type));
            DispatchMetrics.OutboxLag.Record((clock.GetUtcNow() - message.CreatedAt).TotalMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            var attempts = message.Attempts + 1;
            var parked = attempts >= options.Value.OutboxMaxAttempts;
            var delay = Backoff(attempts);
            var error = Truncate($"{ex.GetType().Name}: {ex.Message}", 2000);
            DispatchMetrics.OutboxFailures.Add(1, new KeyValuePair<string, object?>("type", message.Type));
            logger.LogWarning(ex, "Outbox message {MessageId} ({Type}) failed on attempt {Attempt}{Parked}",
                messageId, message.Type, attempts, parked ? "; parked as failed" : $"; retrying in {delay.TotalSeconds:F0}s");
            var delaySeconds = delay.TotalSeconds;
            await db.Database.ExecuteSqlAsync($"""
                UPDATE outbox_messages
                SET attempts = {attempts}, last_error = {error}, locked_by = NULL, locked_until = NULL,
                    available_at = now() + make_interval(secs => {delaySeconds}),
                    failed_at = CASE WHEN {parked} THEN now() ELSE NULL END
                WHERE id = {messageId}
                """, CancellationToken.None);
        }
    }

    /// <summary>Exponential backoff: 2, 4, 8 … seconds, capped at 5 minutes, with ±20% jitter.</summary>
    public static TimeSpan Backoff(int attempt)
    {
        var baseSeconds = Math.Min(300, Math.Pow(2, attempt));
        return TimeSpan.FromSeconds(baseSeconds * (0.8 + Random.Shared.NextDouble() * 0.4));
    }

    private static IDomainEvent? Deserialize(OutboxMessage m) =>
        OutboxRouting.EventTypes.TryGetValue(m.Type, out var type)
            ? (IDomainEvent?)JsonSerializer.Deserialize(m.Payload, type, DispatchJson.Options)
            : throw new InvalidOperationException($"Unknown outbox message type '{m.Type}'.");

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
