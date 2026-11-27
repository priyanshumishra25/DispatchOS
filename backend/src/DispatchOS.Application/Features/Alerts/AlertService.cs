using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Alerts;
using DispatchOS.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Features.Alerts;

public sealed class AlertService(DispatchDbContext db, RequestContext context, TransactionRunner tx, TimeProvider clock)
{
    public async Task<PagedResult<AlertDto>> ListAsync(bool? open, AlertSeverity? severity, int? page, int? pageSize, CancellationToken ct)
    {
        var (p, size) = Paging.Normalise(page, pageSize);
        var q = db.Alerts.AsNoTracking();
        if (open is true) q = q.Where(a => a.AcknowledgedAt == null);
        if (open is false) q = q.Where(a => a.AcknowledgedAt != null);
        if (severity is { } s) q = q.Where(a => a.Severity == s);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(a => a.CreatedAt).Skip((p - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<AlertDto>(items.Select(AlertDto.From).ToList(), p, size, total);
    }

    public async Task<AlertDto> AcknowledgeAsync(Guid id, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var alert = await db.Alerts.SingleOrDefaultAsync(a => a.Id == id, c) ?? throw DomainException.NotFound("alert", id);
            alert.Acknowledge(context.UserId ?? Guid.Empty, clock.GetUtcNow());
            await db.SaveChangesAsync(c);
            return AlertDto.From(alert);
        }, ct);

    /// <summary>
    /// Raises an alert unless an open alert with the same deduplication key exists. Safe under
    /// concurrency: the partial unique index arbitrates and the loser's insert is discarded.
    /// </summary>
    public async Task<bool> RaiseIfNewAsync(OperationalAlert alert, CancellationToken ct)
    {
        if (await db.Alerts.AnyAsync(a => a.DeduplicationKey == alert.DeduplicationKey && a.AcknowledgedAt == null, ct))
            return false;
        db.Alerts.Add(alert);
        return true;
    }
}
