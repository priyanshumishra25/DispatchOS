using System.Reflection;
using DispatchOS.Domain.Common;
using NetArchTest.Rules;

namespace DispatchOS.ArchitectureTests;

public class LayeringTests
{
    private static readonly Assembly Domain = typeof(AggregateRoot).Assembly;
    private static readonly Assembly Application = typeof(DispatchOS.Application.DependencyInjection).Assembly;
    private static readonly Assembly Api = typeof(Program).Assembly;

    [Fact]
    public void Domain_has_no_infrastructure_or_framework_dependencies()
    {
        var result = Types.InAssembly(Domain).ShouldNot().HaveDependencyOnAny(
            "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Npgsql", "FluentValidation",
            "DispatchOS.Application", "DispatchOS.Api", "System.Text.Json").GetResult();
        Assert.True(result.IsSuccessful, Failing(result));
    }

    [Fact]
    public void Application_does_not_depend_on_hosts()
    {
        var result = Types.InAssembly(Application).ShouldNot().HaveDependencyOnAny("DispatchOS.Api", "DispatchOS.Workers").GetResult();
        Assert.True(result.IsSuccessful, Failing(result));
    }

    [Fact]
    public void Domain_assembly_references_only_the_base_class_library()
    {
        var refs = Domain.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Assert.All(refs, r => Assert.True(r.StartsWith("System", StringComparison.Ordinal) || r == "netstandard", $"Unexpected reference {r}"));
    }

    [Fact]
    public void Aggregate_state_cannot_be_set_from_outside_the_domain()
    {
        var offenders = Domain.GetTypes()
            .Where(t => typeof(AggregateRoot).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetProperties().Where(p => p.SetMethod?.IsPublic == true).Select(p => $"{t.Name}.{p.Name}"))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Endpoints_do_not_expose_ef_entities_from_the_domain_assembly()
    {
        // API contracts are DTOs/records; returning domain aggregates directly would leak persistence shape.
        var endpointTypes = Types.InAssembly(Api).That().ResideInNamespace("DispatchOS.Api.Endpoints").GetTypes();
        var leaking = endpointTypes.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => typeof(AggregateRoot).IsAssignableFrom(m.ReturnType))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}").ToList();
        Assert.Empty(leaking);
    }

    private static string Failing(TestResult r) => "Violations: " + string.Join(", ", r.FailingTypeNames ?? []);
}
