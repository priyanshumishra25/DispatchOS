using DispatchOS.Application.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DispatchOS.Application.Persistence;

/// <summary>Used only by `dotnet ef` tooling to build the model for migrations.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<DispatchDbContext>
{
    public DispatchDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<DispatchDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("DISPATCHOS_DESIGN_CONNECTION")
                       ?? "Host=localhost;Database=dispatchos_design;Username=design;Password=design",
                npg => npg.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention()
            .Options;
        return new DispatchDbContext(options, new RequestContext(), TimeProvider.System);
    }
}
