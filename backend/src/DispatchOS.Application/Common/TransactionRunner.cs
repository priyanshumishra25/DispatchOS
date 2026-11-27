using DispatchOS.Application.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace DispatchOS.Application.Common;

/// <summary>
/// Defines the transactional boundary of a command. Runs the work in a READ COMMITTED transaction
/// and retries (with a fresh change tracker) on deadlock or serialization failure. When a
/// transaction is already open (e.g. an idempotent request), the work joins it and the outer
/// owner is responsible for commit and retry.
/// </summary>
public sealed class TransactionRunner(DispatchDbContext db, ILogger<TransactionRunner> logger)
{
    private const int MaxAttempts = 3;

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            return await work(ct);

        for (var attempt = 1; ; attempt++)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var result = await work(ct);
                await tx.CommitAsync(ct);
                return result;
            }
            catch (Exception ex) when (DatabaseErrors.IsTransient(ex) && attempt < MaxAttempts)
            {
                await tx.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                logger.LogWarning("Transient database conflict ({SqlState}) on attempt {Attempt}; retrying",
                    DatabaseErrors.SqlState(ex), attempt);
                DispatchMetrics.TransactionRetries.Add(1);
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 40) * attempt), ct);
            }
        }
    }

    public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct) =>
        ExecuteAsync<bool>(async c => { await work(c); return true; }, ct);
}

/// <summary>Translates PostgreSQL failures into domain errors with stable codes.</summary>
public static class DatabaseErrors
{
    public static string? SqlState(Exception ex) => Find(ex)?.SqlState;

    public static bool IsTransient(Exception ex) =>
        SqlState(ex) is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected;

    public static bool IsUniqueViolation(Exception ex, string? constraint = null) =>
        Find(ex) is { SqlState: PostgresErrorCodes.UniqueViolation } pg &&
        (constraint is null || pg.ConstraintName == constraint);

    public static PostgresException? Find(Exception? ex)
    {
        while (ex is not null)
        {
            if (ex is PostgresException pg) return pg;
            ex = ex.InnerException;
        }
        return null;
    }

    /// <summary>Returns a domain exception for known constraint violations and concurrency failures, else null.</summary>
    public static Domain.Common.DomainException? Translate(Exception ex)
    {
        if (ex is DbUpdateConcurrencyException)
            return Domain.Common.DomainException.Conflict("concurrency.conflict",
                "The resource was modified by another request. Reload and retry.");

        var pg = Find(ex);
        if (pg is null) return null;
        return (pg.SqlState, pg.ConstraintName) switch
        {
            (PostgresErrorCodes.UniqueViolation, "ux_assignments_one_active_per_order") =>
                Domain.Common.DomainException.Conflict("assignment.order_already_assigned", "The order already has an active assignment."),
            (PostgresErrorCodes.CheckViolation, "ck_drivers_capacity_not_exceeded") =>
                Domain.Common.DomainException.Conflict("driver.capacity_exceeded", "The driver is at capacity."),
            (PostgresErrorCodes.UniqueViolation, "ix_orders_organisation_id_reference_number") =>
                Domain.Common.DomainException.Conflict("order.duplicate_reference", "An order with this reference number already exists."),
            (PostgresErrorCodes.UniqueViolation, "ix_drivers_organisation_id_call_sign") =>
                Domain.Common.DomainException.Conflict("driver.duplicate_callsign", "A driver with this call sign already exists."),
            (PostgresErrorCodes.UniqueViolation, "ix_vehicles_organisation_id_registration") =>
                Domain.Common.DomainException.Conflict("vehicle.duplicate_registration", "A vehicle with this registration already exists."),
            (PostgresErrorCodes.UniqueViolation, "ix_drivers_assigned_vehicle_id") =>
                Domain.Common.DomainException.Conflict("vehicle.already_assigned", "The vehicle is already assigned to another driver."),
            (PostgresErrorCodes.UniqueViolation, "ux_simulation_one_live_run_per_org") =>
                Domain.Common.DomainException.Conflict("simulation.already_running", "A simulation is already active for this organisation."),
            (PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected, _) =>
                Domain.Common.DomainException.Conflict("concurrency.contention", "The request conflicted with concurrent activity. Retry."),
            _ => null,
        };
    }
}
