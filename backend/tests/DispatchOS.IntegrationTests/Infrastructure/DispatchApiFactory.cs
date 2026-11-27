using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace DispatchOS.IntegrationTests.Infrastructure;

/// <summary>
/// Boots the real API against a throwaway PostgreSQL 17 container. Background workers are disabled
/// so tests drive the outbox, monitors and simulation ticks deterministically.
/// </summary>
public sealed class DispatchApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Password = "Integration-Test-Pass-2026";
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17.6-alpine")
        .WithDatabase("dispatchos_test")
        .WithUsername("dispatchos")
        .WithPassword("integration_only")
        .Build();

    public string ConnectionString => _postgres.GetConnectionString();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Postgres", ConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Seed:Enabled", "true");
        builder.UseSetting("Seed:DemoPassword", Password);
        builder.UseSetting("Seed:SimulatedFleet", "false");
        builder.UseSetting("Workers:Enabled", "false");
        builder.UseSetting("RateLimiting:AuthPermitsPerMinute", "100000");
    }

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _ = Server; // force host start (migrations + seed)
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    /// <summary>Runs work against the database as the system actor of an organisation.</summary>
    public async Task<T> WithDbAsync<T>(Guid organisationId, Func<DispatchDbContext, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<RequestContext>().SetSystem(organisationId, "test");
        return await work(scope.ServiceProvider.GetRequiredService<DispatchDbContext>());
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<DispatchApiFactory>
{
    // A single shared database; tests run sequentially within the collection for determinism.
    public const string Name = "api";
}
