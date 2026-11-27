using DispatchOS.Application.Common;
using DispatchOS.Application.Identity;
using DispatchOS.Application.Persistence.Records;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Alerts;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using DispatchOS.Domain.Organisations;
using DispatchOS.Domain.Simulation;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Persistence;

/// <summary>
/// EF Core context and unit of work. <see cref="SaveChangesAsync(CancellationToken)"/> collects
/// domain events from tracked aggregates and, in one database transaction, persists:
/// the entity changes, an audit row per auditable event, outbox messages for durable async
/// handlers, and real-time stream events with a gap-free per-organisation sequence.
/// </summary>
public sealed class DispatchDbContext(
    DbContextOptions<DispatchDbContext> options,
    RequestContext requestContext,
    TimeProvider clock)
    : IdentityDbContext<AppUser, AppRole, Guid>(options), IDataProtectionKeyContext
{
    /// <summary>ASP.NET Core Data Protection key ring, shared by all API replicas (cookie encryption).</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<Organisation> Organisations => Set<Organisation>();
    public DbSet<DeliveryOrder> Orders => Set<DeliveryOrder>();
    public DbSet<Driver> Drivers => Set<Driver>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<OperationalAlert> Alerts => Set<OperationalAlert>();
    public DbSet<SimulationRun> SimulationRuns => Set<SimulationRun>();
    public DbSet<TrackingEvent> TrackingEvents => Set<TrackingEvent>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();
    public DbSet<StreamEvent> StreamEvents => Set<StreamEvent>();
    public DbSet<OrganisationEventStream> EventStreams => Set<OrganisationEventStream>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<JobLease> JobLeases => Set<JobLease>();
    public DbSet<CustomerNotification> CustomerNotifications => Set<CustomerNotification>();

    public RequestContext Context => requestContext;

    // Referenced by global query filters; EF Core evaluates it per context instance.
    private Guid? CurrentOrganisationId => requestContext.OrganisationId;

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<OrderStatus>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<OrderPriority>().HaveConversion<string>().HaveMaxLength(16);
        b.Properties<DriverAvailability>().HaveConversion<string>().HaveMaxLength(16);
        b.Properties<VehicleType>().HaveConversion<string>().HaveMaxLength(16);
        b.Properties<VehicleStatus>().HaveConversion<string>().HaveMaxLength(16);
        b.Properties<AssignmentMethod>().HaveConversion<string>().HaveMaxLength(16);
        b.Properties<AssignmentStatus>().HaveConversion<string>().HaveMaxLength(16);
        b.Properties<OrganisationStatus>().HaveConversion<string>().HaveMaxLength(16);
        b.Properties<AlertType>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<AlertSeverity>().HaveConversion<string>().HaveMaxLength(16);
        b.Properties<SimulationStatus>().HaveConversion<string>().HaveMaxLength(16);
        b.Properties<ScenarioKind>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        ModelConfiguration.Apply(b);

        // Tenant isolation: organisation-scoped entities are invisible unless they belong to the
        // organisation of the current request context. Background workers set the context per
        // organisation; cross-organisation maintenance queries must opt out with IgnoreQueryFilters().
        b.Entity<DeliveryOrder>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
        b.Entity<Driver>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
        b.Entity<Vehicle>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
        b.Entity<Assignment>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
        b.Entity<OperationalAlert>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
        b.Entity<SimulationRun>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
        b.Entity<TrackingEvent>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
        b.Entity<AuditEvent>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
        b.Entity<StreamEvent>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
        b.Entity<CustomerNotification>().HasQueryFilter(e => e.OrganisationId == CurrentOrganisationId);
    }

    /// <summary>
    /// Synchronous saves are allowed only when no domain events are pending (e.g. the Data Protection
    /// key store); otherwise events would be silently skipped.
    /// </summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        if (ChangeTracker.Entries<AggregateRoot>().Any(e => e.Entity.DomainEvents.Count > 0))
            throw new NotSupportedException("Use SaveChangesAsync so domain events are processed.");
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var events = CollectDomainEvents();
        var streamEvents = new List<PendingStreamEvent>();
        if (events.Count > 0)
        {
            var now = clock.GetUtcNow();
            foreach (var e in events)
            {
                if (e is IAuditableEvent a) AuditEvents.Add(ToAudit(a));
                if (OutboxRouting.ShouldEnqueue(e)) OutboxMessages.Add(ToOutbox(e, now));
                streamEvents.AddRange(StreamMapping.Map(e, this));
            }
            streamEvents.AddRange(StreamMapping.DriverUpdates(this, events));
        }

        if (streamEvents.Count == 0)
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        var ownTransaction = Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            var written = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            // Sequence allocation is deliberately the LAST write before commit: the stream row lock
            // serialises event-producing transactions per organisation, so we hold it briefly.
            await AppendToStreamAsync(streamEvents, cancellationToken);
            if (ownTransaction is not null) await ownTransaction.CommitAsync(cancellationToken);
            return written;
        }
        catch
        {
            if (ownTransaction is not null) await ownTransaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            if (ownTransaction is not null) await ownTransaction.DisposeAsync();
        }
    }

    private List<IDomainEvent> CollectDomainEvents()
    {
        var aggregates = ChangeTracker.Entries<AggregateRoot>()
            .Where(e => e.State != EntityState.Detached && e.Entity.DomainEvents.Count > 0)
            .Select(e => e.Entity)
            .ToList();
        var events = aggregates.SelectMany(a => a.DomainEvents).OrderBy(e => e.OccurredAt).ToList();
        aggregates.ForEach(a => a.ClearDomainEvents());
        return events;
    }

    private AuditEvent ToAudit(IAuditableEvent e) => new()
    {
        Id = Guid.CreateVersion7(e.OccurredAt),
        OrganisationId = e.OrganisationId,
        AggregateType = e.AggregateType,
        AggregateId = e.AggregateId,
        ActorId = requestContext.UserId,
        ActorLabel = requestContext.Actor,
        Action = e.Action,
        PreviousState = e.PreviousState,
        NewState = e.NewState,
        Data = System.Text.Json.JsonSerializer.Serialize(e, e.GetType(), DispatchJson.Options),
        OccurredAt = e.OccurredAt,
        CorrelationId = requestContext.CorrelationId,
    };

    private OutboxMessage ToOutbox(IDomainEvent e, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        OrganisationId = e.OrganisationId,
        Type = e.GetType().Name,
        Payload = System.Text.Json.JsonSerializer.Serialize(e, e.GetType(), DispatchJson.Options),
        CorrelationId = requestContext.CorrelationId,
        CreatedAt = now,
        AvailableAt = now,
    };

    private async Task AppendToStreamAsync(List<PendingStreamEvent> pending, CancellationToken ct)
    {
        // Lock organisations in a stable order to avoid deadlocks in multi-tenant transactions.
        foreach (var group in pending.GroupBy(p => p.OrganisationId).OrderBy(g => g.Key))
        {
            var items = group.ToList();
            var count = (long)items.Count;
            var last = (await Database.SqlQuery<long>($"""
                INSERT INTO organisation_event_streams AS s (organisation_id, last_sequence)
                VALUES ({group.Key}, {count})
                ON CONFLICT (organisation_id) DO UPDATE SET last_sequence = s.last_sequence + EXCLUDED.last_sequence
                RETURNING s.last_sequence AS "Value"
                """).ToListAsync(ct)).Single();

            var first = last - count + 1;
            for (var i = 0; i < items.Count; i++)
            {
                StreamEvents.Add(new StreamEvent
                {
                    OrganisationId = group.Key,
                    Sequence = first + i,
                    EventId = Guid.CreateVersion7(items[i].OccurredAt),
                    Type = items[i].Type,
                    Payload = items[i].Payload,
                    OccurredAt = items[i].OccurredAt,
                    CorrelationId = requestContext.CorrelationId,
                });
            }
            await base.SaveChangesAsync(true, ct);
            // NOTIFY is transactional: listeners are woken only after commit.
            await Database.ExecuteSqlAsync(
                $"SELECT pg_notify({RealtimeEventTypes.NotifyEventsChannel}, {group.Key.ToString()})", ct);
        }
    }
}

internal sealed record PendingStreamEvent(Guid OrganisationId, string Type, string Payload, DateTimeOffset OccurredAt);
