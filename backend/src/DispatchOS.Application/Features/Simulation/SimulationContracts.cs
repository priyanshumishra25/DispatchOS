using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Simulation;
using FluentValidation;

namespace DispatchOS.Application.Features.Simulation;

public sealed record ScenarioDto(ScenarioKind Kind, string Name, string Description, string Demonstrates,
    int DriverCount, int InitialOrders, double OnDutyFraction);

public sealed record StartSimulationRequest(ScenarioKind Scenario, int? Seed, int Speed = 1);
public sealed record ChangeSpeedRequest(int Speed);

public sealed record StrategyComparisonDto(ScenarioKind Scenario, int Seed, int Ticks, double SimulatedHours,
    IReadOnlyList<OfflineRunResult> Results, IReadOnlyList<string> Notes);

internal sealed class StartSimulationRequestValidator : AbstractValidator<StartSimulationRequest>
{
    public StartSimulationRequestValidator()
    {
        RuleFor(x => x.Scenario).IsInEnum();
        RuleFor(x => x.Speed).Must(s => SimulationRun.AllowedSpeeds.Contains(s)).WithMessage("Speed must be 1, 5 or 10.");
        RuleFor(x => x.Seed).InclusiveBetween(0, int.MaxValue).When(x => x.Seed is not null);
    }
}

internal sealed class ChangeSpeedRequestValidator : AbstractValidator<ChangeSpeedRequest>
{
    public ChangeSpeedRequestValidator() =>
        RuleFor(x => x.Speed).Must(s => SimulationRun.AllowedSpeeds.Contains(s)).WithMessage("Speed must be 1, 5 or 10.");
}

public static class StrategyNames
{
    public static readonly DispatchStrategyKind[] All = Enum.GetValues<DispatchStrategyKind>();
}
