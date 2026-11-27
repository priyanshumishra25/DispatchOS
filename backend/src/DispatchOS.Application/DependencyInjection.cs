using DispatchOS.Application.Background;
using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Alerts;
using DispatchOS.Application.Features.Analytics;
using DispatchOS.Application.Features.Audit;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Features.Fleet;
using DispatchOS.Application.Features.Idempotency;
using DispatchOS.Application.Features.Orders;
using DispatchOS.Application.Features.Realtime;
using DispatchOS.Application.Features.Simulation;
using DispatchOS.Application.Features.Tracking;
using DispatchOS.Application.Persistence;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DispatchOS.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddDispatchApplication(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("ConnectionStrings:Postgres is not configured (set ConnectionStrings__Postgres).");

        var dataSource = new NpgsqlDataSourceBuilder(connectionString).Build();
        services.AddSingleton(dataSource);
        services.AddDbContext<DispatchDbContext>(o => o
            .UseNpgsql(dataSource, npg => npg.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention());

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<RequestContext>();
        services.AddScoped<TransactionRunner>();
        services.AddScoped<OrderWorkflow>();
        services.AddScoped<OrderService>();
        services.AddScoped<AssignmentService>();
        services.AddScoped<DriverService>();
        services.AddScoped<VehicleService>();
        services.AddScoped<TrackingService>();
        services.AddScoped<AuditService>();
        services.AddScoped<AlertService>();
        services.AddScoped<AnalyticsService>();
        services.AddScoped<RealtimeService>();
        services.AddScoped<IdempotencyService>();
        services.AddScoped<SimulationService>();

        services.AddValidatorsFromAssemblyContaining<RequestContext>(includeInternalTypes: true);

        services.AddScoped<IOutboxHandler, DeliveryFailedAlertHandler>();
        services.AddScoped<IOutboxHandler, DeliveryDelayedAlertHandler>();
        services.AddScoped<IOutboxHandler, DriverUnavailableAlertHandler>();
        services.AddScoped<IOutboxHandler, CustomerNotificationHandler>();

        services.Configure<WorkerOptions>(configuration.GetSection(WorkerOptions.Section));
        services.Configure<Seeding.SeedOptions>(configuration.GetSection(Seeding.SeedOptions.Section));
        services.AddSingleton<WorkerIdentity>();
        services.AddSingleton<LeaseService>();
        services.AddSingleton<SimulationTickProcessor>();
        return services;
    }

    /// <summary>Registers the background workers (outbox, monitors, simulation).</summary>
    public static IServiceCollection AddDispatchWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHostedService<OutboxProcessor>();
        services.AddHostedService<LateDeliveryMonitor>();
        services.AddHostedService<StaleLocationMonitor>();
        services.AddHostedService<MaintenanceJob>();
        if (configuration.GetValue(WorkerOptions.Section + ":SimulationEnabled", true))
            services.AddHostedService<SimulationRunner>();
        return services;
    }
}
