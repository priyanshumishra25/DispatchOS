using System.Security.Cryptography;
using System.Text;
using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Persistence.Records;
using DispatchOS.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DispatchOS.Application.Features.Idempotency;

public sealed record IdempotentOutcome(int StatusCode, string Body, bool Replayed);

/// <summary>
/// Idempotency for retryable mutations (<c>Idempotency-Key</c> header).
/// <para>
/// The key row is inserted at the START of the same transaction as the mutation. A concurrent
/// duplicate blocks on the primary-key index until the first transaction finishes: if it
/// committed, the duplicate gets a unique violation and replays the stored response; if it rolled
/// back, the duplicate proceeds as the first attempt. Only successful responses are stored, so a
/// request that failed may be retried with the same key. Reusing a key with a different payload
/// is rejected (422).
/// </para>
/// </summary>
public sealed class IdempotencyService(DispatchDbContext db, RequestContext context, TimeProvider clock,
    ILogger<IdempotencyService> logger)
{
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    public static string Hash(string method, string path, string body)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{method}\n{path}\n{body}"));
        return Convert.ToHexString(bytes);
    }

    public async Task<IdempotentOutcome> ExecuteAsync(string key, string requestHash, int successStatus,
        Func<CancellationToken, Task<object>> work, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
            throw new DomainException("idempotency.invalid_key", "Idempotency-Key must be 1–100 characters.");
        var org = context.RequiredOrganisationId;
        var user = context.UserId ?? throw new InvalidOperationException("Idempotency requires a user.");

        for (var attempt = 1; ; attempt++)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // ON CONFLICT DO NOTHING waits for a concurrent in-flight insert of the same key to finish,
            // then inserts nothing if it committed — without aborting this transaction.
            var inserted = await db.Database.ExecuteSqlAsync($"""
                INSERT INTO idempotency_records (organisation_id, user_id, key, request_hash, created_at)
                VALUES ({org}, {user}, {key}, {requestHash}, {clock.GetUtcNow()})
                ON CONFLICT DO NOTHING
                """, ct);
            if (inserted == 0)
            {
                await tx.RollbackAsync(CancellationToken.None);
                return await ReplayAsync(org, user, key, requestHash, ct);
            }
            var record = await db.IdempotencyRecords.SingleAsync(r => r.OrganisationId == org && r.UserId == user && r.Key == key, ct);

            try
            {
                var result = await work(ct);
                var body = DispatchJson.Serialize(result);
                record.ResponseStatus = successStatus;
                record.ResponseBody = body;
                record.CompletedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return new IdempotentOutcome(successStatus, body, false);
            }
            catch (Exception ex) when (DatabaseErrors.IsTransient(ex) && attempt < 3)
            {
                await tx.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                logger.LogWarning("Transient conflict in idempotent request {Key}; retrying", key);
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                throw;
            }
        }
    }

    private async Task<IdempotentOutcome> ReplayAsync(Guid org, Guid user, string key, string hash, CancellationToken ct)
    {
        var existing = await db.IdempotencyRecords.AsNoTracking()
            .SingleAsync(r => r.OrganisationId == org && r.UserId == user && r.Key == key, ct);
        if (!string.Equals(existing.RequestHash, hash, StringComparison.Ordinal))
            throw new DomainException("idempotency.key_reused",
                "This Idempotency-Key was already used with a different request payload.");
        if (existing.ResponseStatus is null || existing.ResponseBody is null)
            throw DomainException.Conflict("idempotency.in_progress", "A request with this Idempotency-Key is still in progress.");
        return new IdempotentOutcome(existing.ResponseStatus.Value, existing.ResponseBody, true);
    }
}
