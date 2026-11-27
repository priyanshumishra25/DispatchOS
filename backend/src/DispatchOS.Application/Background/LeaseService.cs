using DispatchOS.Application.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DispatchOS.Application.Background;

/// <summary>
/// PostgreSQL-backed leases for singleton jobs across replicas. A lease is acquired if free,
/// expired, or already ours; the database clock is used to avoid cross-host clock skew.
/// </summary>
public sealed class LeaseService(IServiceScopeFactory scopes, WorkerIdentity identity)
{
    public async Task<bool> TryAcquireAsync(string name, TimeSpan ttl, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
        var seconds = ttl.TotalSeconds;
        var tokens = await db.Database.SqlQuery<long>($"""
            INSERT INTO job_leases AS l (name, owner, expires_at, fencing_token)
            VALUES ({name}, {identity.Id}, now() + make_interval(secs => {seconds}), 1)
            ON CONFLICT (name) DO UPDATE
              SET owner = EXCLUDED.owner, expires_at = EXCLUDED.expires_at, fencing_token = l.fencing_token + 1
              WHERE l.owner = EXCLUDED.owner OR l.expires_at < now()
            RETURNING l.fencing_token AS "Value"
            """).ToListAsync(ct);
        return tokens.Count == 1;
    }

    public async Task ReleaseAsync(string name, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DispatchDbContext>();
        await db.Database.ExecuteSqlAsync(
            $"UPDATE job_leases SET expires_at = now() WHERE name = {name} AND owner = {identity.Id}", ct);
    }
}
