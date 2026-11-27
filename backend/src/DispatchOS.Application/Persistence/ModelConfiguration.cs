using DispatchOS.Application.Identity;
using DispatchOS.Application.Persistence.Records;
using DispatchOS.Domain.Alerts;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using DispatchOS.Domain.Organisations;
using DispatchOS.Domain.Simulation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DispatchOS.Application.Persistence;

/// <summary>
/// Table mappings, constraints and indexes. Critical invariants are enforced by PostgreSQL so
/// that a bug in application code cannot corrupt state (defence in depth).
/// Module ownership: see docs/domain-model.md.
/// </summary>
internal static class ModelConfiguration
{
    private const string ActiveOrderStatuses = "'Assigned','EnRouteToPickup','PickedUp','InTransit'";

    public static void Apply(ModelBuilder b)
    {
        Identity(b);
        b.Entity<Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey>().ToTable("data_protection_keys");

        b.Entity<Organisation>(e =>
        {
            e.ToTable("organisations");
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<DeliveryOrder>(e =>
        {
            e.ToTable("orders", t =>
            {
                t.HasCheckConstraint("ck_orders_weight_positive", "weight_kg > 0");
                t.HasCheckConstraint("ck_orders_attempts_nonnegative", "attempt_count >= 0");
                // An order that holds driver capacity must name its driver; a pending order must not.
                t.HasCheckConstraint("ck_orders_active_has_driver",
                    $"status NOT IN ({ActiveOrderStatuses}) OR assigned_driver_id IS NOT NULL");
                t.HasCheckConstraint("ck_orders_pending_has_no_driver",
                    "status <> 'Pending' OR assigned_driver_id IS NULL");
            });
            Aggregate(e);
            e.Property(x => x.ReferenceNumber).HasMaxLength(32);
            e.Property(x => x.CustomerName).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.Property(x => x.WeightKg).HasPrecision(9, 2);
            e.Property(x => x.LastFailureReason).HasMaxLength(500);
            e.Property(x => x.CancellationReason).HasMaxLength(500);
            e.Property(x => x.Version).IsConcurrencyToken();
            LocationColumns(e, x => x.Pickup, "pickup");
            LocationColumns(e, x => x.Dropoff, "dropoff");
            e.HasIndex(x => new { x.OrganisationId, x.ReferenceNumber }).IsUnique();
            e.HasIndex(x => new { x.OrganisationId, x.Status });
            e.HasIndex(x => new { x.OrganisationId, x.CreatedAt });
            e.HasIndex(x => new { x.OrganisationId, x.DeliveredAt }).HasFilter("delivered_at IS NOT NULL");
            e.HasIndex(x => x.AssignedDriverId).HasFilter($"status IN ({ActiveOrderStatuses})");
            e.HasIndex(x => x.DeliverBy).HasFilter($"is_delayed = false AND status IN ('Pending',{ActiveOrderStatuses})")
                .HasDatabaseName("ix_orders_late_candidates");
            e.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Driver>().WithMany().HasForeignKey(x => x.AssignedDriverId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Driver>(e =>
        {
            e.ToTable("drivers", t =>
            {
                // The capacity invariant is guaranteed by the database, not only by application code.
                t.HasCheckConstraint("ck_drivers_capacity_not_exceeded", "active_assignment_count <= maximum_capacity");
                t.HasCheckConstraint("ck_drivers_active_nonnegative", "active_assignment_count >= 0");
                t.HasCheckConstraint("ck_drivers_loaded_within_active", "loaded_order_count >= 0 AND loaded_order_count <= active_assignment_count");
                t.HasCheckConstraint("ck_drivers_capacity_range", "maximum_capacity BETWEEN 1 AND 10");
            });
            Aggregate(e);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.CallSign).HasMaxLength(16);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.OrganisationId, x.CallSign }).IsUnique();
            e.HasIndex(x => new { x.OrganisationId, x.AvailabilityStatus });
            e.HasIndex(x => x.AssignedVehicleId).IsUnique().HasFilter("assigned_vehicle_id IS NOT NULL");
            e.HasIndex(x => x.UserId).IsUnique().HasFilter("user_id IS NOT NULL");
            e.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Vehicle>().WithMany().HasForeignKey(x => x.AssignedVehicleId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Vehicle>(e =>
        {
            e.ToTable("vehicles", t => t.HasCheckConstraint("ck_vehicles_capacity_positive", "capacity_kg > 0"));
            Aggregate(e);
            e.Property(x => x.Registration).HasMaxLength(16);
            e.Property(x => x.CapacityKg).HasPrecision(9, 2);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.OrganisationId, x.Registration }).IsUnique();
            e.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Assignment>(e =>
        {
            e.ToTable("assignments");
            e.Property(x => x.ReleaseReason).HasMaxLength(500);
            e.Property(x => x.Explanation).HasColumnType("jsonb");
            e.Property(x => x.Version).IsConcurrencyToken();
            // At most one active assignment per order — enforced by the database.
            e.HasIndex(x => x.OrderId).IsUnique().HasFilter("status = 'Active'")
                .HasDatabaseName("ux_assignments_one_active_per_order");
            e.HasIndex(x => new { x.DriverId, x.Status });
            e.HasIndex(x => new { x.OrganisationId, x.AssignedAt });
            e.HasOne<DeliveryOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Driver>().WithMany().HasForeignKey(x => x.DriverId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OperationalAlert>(e =>
        {
            e.ToTable("operational_alerts");
            Aggregate(e);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.Property(x => x.DeduplicationKey).HasMaxLength(200);
            e.HasIndex(x => new { x.OrganisationId, x.DeduplicationKey }).IsUnique()
                .HasFilter("acknowledged_at IS NULL").HasDatabaseName("ux_alerts_open_dedup");
            e.HasIndex(x => new { x.OrganisationId, x.CreatedAt });
        });

        b.Entity<SimulationRun>(e =>
        {
            e.ToTable("simulation_runs");
            Aggregate(e);
            e.Property(x => x.EngineState).HasColumnType("jsonb");
            e.Property(x => x.LeaseOwner).HasMaxLength(200);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.OrganisationId).IsUnique().HasFilter("status <> 'Stopped'")
                .HasDatabaseName("ux_simulation_one_live_run_per_org");
            e.HasIndex(x => x.Status);
        });
        b.Entity<DeliveryOrder>().HasIndex(x => x.SimulationRunId).HasFilter("simulation_run_id IS NOT NULL");

        b.Entity<TrackingEvent>(e =>
        {
            e.ToTable("tracking_events");
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.Source).HasMaxLength(16);
            e.HasIndex(x => new { x.DriverId, x.Timestamp });
            e.HasIndex(x => x.Timestamp);
        });

        b.Entity<AuditEvent>(e =>
        {
            e.ToTable("audit_events");
            e.Property(x => x.AggregateType).HasMaxLength(32);
            e.Property(x => x.Action).HasMaxLength(64);
            e.Property(x => x.ActorLabel).HasMaxLength(200);
            e.Property(x => x.PreviousState).HasMaxLength(64);
            e.Property(x => x.NewState).HasMaxLength(64);
            e.Property(x => x.Data).HasColumnType("jsonb");
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.HasIndex(x => new { x.OrganisationId, x.AggregateType, x.AggregateId, x.OccurredAt });
            e.HasIndex(x => new { x.OrganisationId, x.OccurredAt });
            e.HasIndex(x => x.CorrelationId);
        });

        b.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox_messages");
            e.Property(x => x.Type).HasMaxLength(100);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.Property(x => x.LockedBy).HasMaxLength(200);
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.HasIndex(x => x.AvailableAt).HasFilter("processed_at IS NULL AND failed_at IS NULL")
                .HasDatabaseName("ix_outbox_pending");
        });

        b.Entity<ProcessedMessage>(e =>
        {
            e.ToTable("processed_messages");
            e.HasKey(x => new { x.MessageId, x.Handler });
            e.Property(x => x.Handler).HasMaxLength(100);
        });

        b.Entity<StreamEvent>(e =>
        {
            e.ToTable("stream_events");
            e.HasKey(x => new { x.OrganisationId, x.Sequence });
            e.Property(x => x.Type).HasMaxLength(64);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.HasIndex(x => x.EventId).IsUnique();
            e.HasIndex(x => x.OccurredAt);
        });

        b.Entity<OrganisationEventStream>(e =>
        {
            e.ToTable("organisation_event_streams");
            e.HasKey(x => x.OrganisationId);
        });

        b.Entity<IdempotencyRecord>(e =>
        {
            e.ToTable("idempotency_records");
            e.HasKey(x => new { x.OrganisationId, x.UserId, x.Key });
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.RequestHash).HasMaxLength(64);
            e.Property(x => x.ResponseBody).HasColumnType("jsonb");
            e.HasIndex(x => x.CreatedAt);
        });

        b.Entity<JobLease>(e =>
        {
            e.ToTable("job_leases");
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Owner).HasMaxLength(200);
        });

        b.Entity<CustomerNotification>(e =>
        {
            e.ToTable("customer_notifications");
            e.Property(x => x.Channel).HasMaxLength(16);
            e.Property(x => x.Template).HasMaxLength(64);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.HasIndex(x => new { x.SourceMessageId, x.Template }).IsUnique();
            e.HasIndex(x => new { x.OrganisationId, x.OrderId });
        });
    }

    private static void Aggregate<T>(EntityTypeBuilder<T> e) where T : AggregateRoot
    {
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Ignore(x => x.DomainEvents);
    }

    private static void LocationColumns(EntityTypeBuilder<DeliveryOrder> e,
        System.Linq.Expressions.Expression<Func<DeliveryOrder, Location?>> nav, string prefix)
    {
        e.ComplexProperty(nav, c =>
        {
            c.IsRequired();
            c.Property(x => x.Address).HasColumnName($"{prefix}_address").HasMaxLength(300);
            c.Property(x => x.Latitude).HasColumnName($"{prefix}_latitude");
            c.Property(x => x.Longitude).HasColumnName($"{prefix}_longitude");
            c.Property(x => x.Zone).HasColumnName($"{prefix}_zone").HasMaxLength(64);
        });
    }

    private static void Identity(ModelBuilder b)
    {
        b.Entity<AppUser>(e =>
        {
            e.ToTable("users");
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.HasIndex(x => x.OrganisationId);
            e.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrganisationId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<AppRole>().ToTable("roles");
        b.Entity<Microsoft.AspNetCore.Identity.IdentityUserRole<Guid>>().ToTable("user_roles");
        b.Entity<Microsoft.AspNetCore.Identity.IdentityUserClaim<Guid>>().ToTable("user_claims");
        b.Entity<Microsoft.AspNetCore.Identity.IdentityUserLogin<Guid>>().ToTable("user_logins");
        b.Entity<Microsoft.AspNetCore.Identity.IdentityUserToken<Guid>>().ToTable("user_tokens");
        b.Entity<Microsoft.AspNetCore.Identity.IdentityRoleClaim<Guid>>().ToTable("role_claims");
    }
}
