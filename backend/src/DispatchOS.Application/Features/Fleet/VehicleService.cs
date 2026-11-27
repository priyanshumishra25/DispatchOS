using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Fleet;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Application.Features.Fleet;

public sealed class VehicleService(DispatchDbContext db, RequestContext context, TransactionRunner tx, TimeProvider clock)
{
    public async Task<PagedResult<VehicleDto>> ListAsync(VehicleStatus? status, VehicleType? type, string? search,
        int? page, int? pageSize, CancellationToken ct)
    {
        var (p, size) = Paging.Normalise(page, pageSize);
        var q = from v in db.Vehicles.AsNoTracking()
                join d in db.Drivers.AsNoTracking() on v.Id equals d.AssignedVehicleId into dj
                from d in dj.DefaultIfEmpty()
                select new { v, d };
        if (status is { } s) q = q.Where(x => x.v.OperationalStatus == s);
        if (type is { } t) q = q.Where(x => x.v.VehicleType == t);
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(x => EF.Functions.ILike(x.v.Registration, $"%{search.Trim()}%"));
        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(x => x.v.Registration).Skip((p - 1) * size).Take(size)
            .Select(x => new VehicleDto(x.v.Id, x.v.Registration, x.v.VehicleType, x.v.CapacityKg, x.v.OperationalStatus,
                x.d == null ? null : x.d.Id, x.d == null ? null : x.d.CallSign, x.v.IsSimulated, x.v.Version))
            .ToListAsync(ct);
        return new PagedResult<VehicleDto>(items, p, size, total);
    }

    public async Task<VehicleDto> CreateAsync(CreateVehicleRequest r, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var vehicle = Vehicle.Create(context.RequiredOrganisationId, r.Registration, r.VehicleType,
                r.CapacityKg ?? Vehicle.DefaultCapacityKg(r.VehicleType), clock.GetUtcNow());
            db.Vehicles.Add(vehicle);
            await db.SaveChangesAsync(c);
            return ToDto(vehicle, null);
        }, ct);

    public async Task<VehicleDto> UpdateAsync(Guid id, UpdateVehicleRequest r, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var vehicle = await Load(id, c);
            vehicle.Update(r.VehicleType, r.CapacityKg, r.ExpectedVersion);
            await db.SaveChangesAsync(c);
            return ToDto(vehicle, await DriverOf(id, c));
        }, ct);

    public async Task<VehicleDto> SetStatusAsync(Guid id, SetVehicleStatusRequest r, CancellationToken ct) =>
        await tx.ExecuteAsync(async c =>
        {
            var vehicle = await Load(id, c);
            vehicle.EnsureVersion(r.ExpectedVersion);
            var driver = await DriverOf(id, c);
            if (r.Status != VehicleStatus.Active && driver is { ActiveAssignmentCount: > 0 })
                throw DomainException.Conflict("vehicle.in_use",
                    $"Driver {driver.CallSign} has active work in this vehicle. Mark the driver unavailable first.");
            vehicle.SetStatus(r.Status);
            await db.SaveChangesAsync(c);
            return ToDto(vehicle, driver);
        }, ct);

    private async Task<Vehicle> Load(Guid id, CancellationToken ct) =>
        await db.Vehicles.SingleOrDefaultAsync(v => v.Id == id, ct) ?? throw DomainException.NotFound("vehicle", id);

    private Task<Driver?> DriverOf(Guid vehicleId, CancellationToken ct) =>
        db.Drivers.AsNoTracking().SingleOrDefaultAsync(d => d.AssignedVehicleId == vehicleId, ct);

    private static VehicleDto ToDto(Vehicle v, Driver? d) => new(v.Id, v.Registration, v.VehicleType, v.CapacityKg,
        v.OperationalStatus, d?.Id, d?.CallSign, v.IsSimulated, v.Version);
}
