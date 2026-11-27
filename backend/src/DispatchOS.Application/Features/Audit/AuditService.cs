using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Features.Audit;

public sealed record AuditQuery(string? AggregateType = null, Guid? AggregateId = null, string? Action = null,
    string? Actor = null, string? CorrelationId = null, DateTimeOffset? From = null, DateTimeOffset? To = null,
    int? Page = null, int? PageSize = null);

public sealed record AuditEventDto(Guid Id, string AggregateType, Guid AggregateId, Guid? ActorId, string Actor,
    string Action, string? PreviousState, string? NewState, string? Data, DateTimeOffset OccurredAt, string CorrelationId);

public sealed class AuditService(DispatchDbContext db)
{
    public async Task<PagedResult<AuditEventDto>> ListAsync(AuditQuery q, CancellationToken ct)
    {
        var (page, size) = Paging.Normalise(q.Page, q.PageSize);
        var query = db.AuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q.AggregateType)) query = query.Where(e => e.AggregateType == q.AggregateType);
        if (q.AggregateId is { } id) query = query.Where(e => e.AggregateId == id);
        if (!string.IsNullOrWhiteSpace(q.Action)) query = query.Where(e => e.Action.StartsWith(q.Action));
        if (!string.IsNullOrWhiteSpace(q.Actor)) query = query.Where(e => EF.Functions.ILike(e.ActorLabel, $"%{q.Actor}%"));
        if (!string.IsNullOrWhiteSpace(q.CorrelationId)) query = query.Where(e => e.CorrelationId == q.CorrelationId);
        if (q.From is { } from) query = query.Where(e => e.OccurredAt >= from);
        if (q.To is { } to) query = query.Where(e => e.OccurredAt < to);

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id)
            .Skip((page - 1) * size).Take(size)
            .Select(e => new AuditEventDto(e.Id, e.AggregateType, e.AggregateId, e.ActorId, e.ActorLabel, e.Action,
                e.PreviousState, e.NewState, e.Data, e.OccurredAt, e.CorrelationId))
            .ToListAsync(ct);
        return new PagedResult<AuditEventDto>(items, page, size, total);
    }
}
