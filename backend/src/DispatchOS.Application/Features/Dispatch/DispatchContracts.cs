using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Simulation;
using FluentValidation;

namespace DispatchOS.Application.Features.Dispatch;

public sealed record AssignOrderRequest(Guid OrderId, Guid DriverId, int ExpectedVersion);

public sealed record ReassignOrderRequest(Guid DriverId, int ExpectedVersion, string? Reason);

public sealed record AutoAssignRequest(Guid OrderId, int? ExpectedVersion, DispatchStrategyKind Strategy = DispatchStrategyKind.Weighted);

public sealed record AutoDispatchBatchRequest(int MaxAssignments = 50, DispatchStrategyKind Strategy = DispatchStrategyKind.Weighted);

public sealed record AssignmentResultDto(Guid AssignmentId, OrderSummaryDto Order, DriverSummaryDto Driver, CandidateScoreDto? Score);

public sealed record CandidateScoreDto(
    Guid DriverId, string CallSign, double Score, ScoreFactors Factors, double PickupDistanceKm,
    double EstimatedPickupMinutes, DateTimeOffset ProjectedDeliveryAt);

public sealed record ExcludedCandidateDto(Guid DriverId, string CallSign, string Reason);

public sealed record DispatchRecommendationDto(
    Guid OrderId, string ReferenceNumber, DispatchStrategyKind Strategy, ScoreWeights Weights,
    CandidateScoreDto? Selected, IReadOnlyList<CandidateScoreDto> Ranked, IReadOnlyList<ExcludedCandidateDto> Excluded,
    IReadOnlyList<string> Assumptions, double DecisionMilliseconds)
{
    public static CandidateScoreDto ToDto(ScoredCandidate c) => new(c.DriverId, c.CallSign, c.Score, c.Factors,
        c.PickupDistanceKm, Math.Round(c.EstimatedPickupTime.TotalMinutes, 1), c.ProjectedDeliveryAt);

    public static DispatchRecommendationDto From(DispatchDecision d, double ms) => new(
        d.Order.OrderId, d.Order.ReferenceNumber, d.Strategy, d.Weights,
        d.Selected is null ? null : ToDto(d.Selected),
        d.Ranked.Select(ToDto).ToList(),
        d.Excluded.Select(e => new ExcludedCandidateDto(e.DriverId, e.CallSign, e.Reason)).ToList(),
        DispatchDecision.Assumptions, Math.Round(ms, 3));
}

public sealed record AutoDispatchBatchResult(int Considered, int Assigned, int Conflicts, int Unassignable,
    IReadOnlyList<AssignmentResultDto> Assignments);

public sealed record StrategyComparisonRequest(ScenarioKind Scenario, int Seed, int Ticks);

internal sealed class AssignOrderRequestValidator : AbstractValidator<AssignOrderRequest>
{
    public AssignOrderRequestValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.DriverId).NotEmpty();
        RuleFor(x => x.ExpectedVersion).GreaterThan(0);
    }
}

internal sealed class ReassignOrderRequestValidator : AbstractValidator<ReassignOrderRequest>
{
    public ReassignOrderRequestValidator()
    {
        RuleFor(x => x.DriverId).NotEmpty();
        RuleFor(x => x.ExpectedVersion).GreaterThan(0);
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}

internal sealed class StrategyComparisonRequestValidator : AbstractValidator<StrategyComparisonRequest>
{
    public StrategyComparisonRequestValidator()
    {
        RuleFor(x => x.Scenario).IsInEnum();
        RuleFor(x => x.Ticks).InclusiveBetween(10, 2000);
    }
}

internal sealed class AutoDispatchBatchRequestValidator : AbstractValidator<AutoDispatchBatchRequest>
{
    public AutoDispatchBatchRequestValidator()
    {
        RuleFor(x => x.MaxAssignments).InclusiveBetween(1, 500);
        RuleFor(x => x.Strategy).IsInEnum();
    }
}
