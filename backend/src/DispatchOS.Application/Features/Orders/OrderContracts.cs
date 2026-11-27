using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Orders;
using FluentValidation;

namespace DispatchOS.Application.Features.Orders;

public sealed record LocationInput(string Address, double Latitude, double Longitude, string? Zone);

public sealed record CreateOrderRequest(
    string CustomerName,
    LocationInput Pickup,
    LocationInput Dropoff,
    OrderPriority Priority,
    decimal WeightKg,
    DateTimeOffset DeliverBy,
    DateTimeOffset? ScheduledPickupAt,
    string? Notes,
    string? ReferenceNumber);

public sealed record OrderTransitionRequest(OrderAction Action, string? Reason, int? ExpectedVersion);

public sealed record OrderListQuery(
    OrderStatus[]? Status = null,
    OrderPriority? Priority = null,
    Guid? DriverId = null,
    string? Search = null,
    bool? Delayed = null,
    bool? Simulated = null,
    DateTimeOffset? CreatedFrom = null,
    DateTimeOffset? CreatedTo = null,
    string? Sort = null,
    int? Page = null,
    int? PageSize = null);

public sealed record AssignmentHistoryDto(
    Guid Id, Guid DriverId, string DriverCallSign, string DriverName, AssignmentMethod Method, AssignmentStatus Status,
    DateTimeOffset AssignedAt, DateTimeOffset? ReleasedAt, string? ReleaseReason, double? Score, Guid? AssignedBy);

public sealed record TimelineEntryDto(
    Guid Id, string Action, string? PreviousState, string? NewState, string Actor, DateTimeOffset OccurredAt,
    string CorrelationId, string? Data);

public sealed record OrderDetailDto(
    OrderSummaryDto Order,
    string? Notes,
    string? CancellationReason,
    bool IsAtRisk,
    double StraightLineDistanceKm,
    DateTimeOffset? EstimatedDeliveryAt,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<AssignmentHistoryDto> Assignments,
    IReadOnlyList<TimelineEntryDto> Timeline);

internal sealed class LocationInputValidator : AbstractValidator<LocationInput>
{
    public LocationInputValidator()
    {
        RuleFor(x => x.Address).NotEmpty().MaximumLength(300);
        RuleFor(x => x.Latitude).InclusiveBetween(-90, 90);
        RuleFor(x => x.Longitude).InclusiveBetween(-180, 180);
        RuleFor(x => x.Zone).MaximumLength(64);
    }
}

internal sealed class CreateOrderRequestValidator : AbstractValidator<CreateOrderRequest>
{
    public CreateOrderRequestValidator(TimeProvider clock)
    {
        RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Pickup).NotNull().SetValidator(new LocationInputValidator());
        RuleFor(x => x.Dropoff).NotNull().SetValidator(new LocationInputValidator());
        RuleFor(x => x.Priority).IsInEnum();
        RuleFor(x => x.WeightKg).GreaterThan(0).LessThanOrEqualTo(DeliveryOrder.MaxWeightKg);
        RuleFor(x => x.DeliverBy).Must(d => d > clock.GetUtcNow()).WithMessage("Delivery deadline must be in the future.");
        RuleFor(x => x.ScheduledPickupAt).Must((r, sp) => sp is null || sp < r.DeliverBy)
            .WithMessage("Scheduled pickup must be before the delivery deadline.");
        RuleFor(x => x.Notes).MaximumLength(2000);
        RuleFor(x => x.ReferenceNumber).MaximumLength(32).Matches("^[A-Za-z0-9-]+$").When(x => x.ReferenceNumber is not null);
    }
}

internal sealed class OrderTransitionRequestValidator : AbstractValidator<OrderTransitionRequest>
{
    public OrderTransitionRequestValidator()
    {
        RuleFor(x => x.Action).IsInEnum();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500)
            .When(x => x.Action is OrderAction.Fail or OrderAction.Cancel)
            .WithMessage("A reason is required to fail or cancel an order.");
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}
