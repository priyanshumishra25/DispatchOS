using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Fleet;
using FluentValidation;

namespace DispatchOS.Application.Features.Fleet;

public enum DutyStatus
{
    OnDuty,
    Offline,
    Unavailable,
}

public sealed record CreateDriverRequest(string Name, string CallSign, int MaximumCapacity, Guid? VehicleId, Guid? UserId);
public sealed record UpdateDriverRequest(string Name, int MaximumCapacity, int ExpectedVersion);
public sealed record SetDutyStatusRequest(DutyStatus Status, string? Reason, int? ExpectedVersion, bool FailLoadedOrders = false);
public sealed record AssignVehicleRequest(Guid? VehicleId, int ExpectedVersion);

public sealed record DriverListQuery(DriverAvailability[]? Status = null, string? Search = null, bool? Simulated = null,
    string? Sort = null, int? Page = null, int? PageSize = null);

public sealed record VehicleDto(Guid Id, string Registration, VehicleType VehicleType, decimal CapacityKg,
    VehicleStatus OperationalStatus, Guid? AssignedDriverId, string? AssignedDriverCallSign, bool IsSimulated, int Version);

public sealed record DriverPerformanceDto(int Delivered, int Failed, int OnTime, double? OnTimeRate,
    double? AverageDeliveryMinutes, int AssignmentsTotal, DateTimeOffset WindowStart);

public sealed record DriverDetailDto(
    DriverSummaryDto Driver, VehicleDto? Vehicle, IReadOnlyList<OrderSummaryDto> ActiveOrders,
    IReadOnlyList<DriverAssignmentHistoryDto> RecentAssignments, DriverPerformanceDto Performance,
    bool LocationIsStale);

public sealed record DriverAssignmentHistoryDto(Guid AssignmentId, Guid OrderId, string ReferenceNumber,
    Domain.Dispatch.AssignmentMethod Method, Domain.Dispatch.AssignmentStatus Status, DateTimeOffset AssignedAt,
    DateTimeOffset? ReleasedAt, string? ReleaseReason);

public sealed record CreateVehicleRequest(string Registration, VehicleType VehicleType, decimal? CapacityKg);
public sealed record UpdateVehicleRequest(VehicleType VehicleType, decimal CapacityKg, int ExpectedVersion);
public sealed record SetVehicleStatusRequest(VehicleStatus Status, int ExpectedVersion);

internal sealed class CreateDriverRequestValidator : AbstractValidator<CreateDriverRequest>
{
    public CreateDriverRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.CallSign).NotEmpty().MaximumLength(16).Matches("^[A-Za-z0-9-]+$");
        RuleFor(x => x.MaximumCapacity).InclusiveBetween(1, Driver.MaxCapacityLimit);
    }
}

internal sealed class UpdateDriverRequestValidator : AbstractValidator<UpdateDriverRequest>
{
    public UpdateDriverRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.MaximumCapacity).InclusiveBetween(1, Driver.MaxCapacityLimit);
        RuleFor(x => x.ExpectedVersion).GreaterThan(0);
    }
}

internal sealed class SetDutyStatusRequestValidator : AbstractValidator<SetDutyStatusRequest>
{
    public SetDutyStatusRequestValidator()
    {
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.Reason).NotEmpty().When(x => x.Status == DutyStatus.Unavailable)
            .WithMessage("A reason is required when marking a driver unavailable.");
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}

internal sealed class CreateVehicleRequestValidator : AbstractValidator<CreateVehicleRequest>
{
    public CreateVehicleRequestValidator()
    {
        RuleFor(x => x.Registration).NotEmpty().MaximumLength(16).Matches("^[A-Za-z0-9-]+$");
        RuleFor(x => x.VehicleType).IsInEnum();
        RuleFor(x => x.CapacityKg).GreaterThan(0).LessThanOrEqualTo(30000).When(x => x.CapacityKg is not null);
    }
}

internal sealed class UpdateVehicleRequestValidator : AbstractValidator<UpdateVehicleRequest>
{
    public UpdateVehicleRequestValidator()
    {
        RuleFor(x => x.VehicleType).IsInEnum();
        RuleFor(x => x.CapacityKg).GreaterThan(0).LessThanOrEqualTo(30000);
    }
}
