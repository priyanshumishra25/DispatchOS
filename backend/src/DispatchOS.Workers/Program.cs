using DispatchOS.Application;
using DispatchOS.Application.Common;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Npgsql;

// Dedicated background-processing host: outbox, monitors and the simulation runner.
// Safe to run with multiple replicas (database leases and SKIP LOCKED claiming).
var builder = Host.CreateApplicationBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.IncludeScopes = true;
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
});

builder.Services.AddDispatchApplication(builder.Configuration);
builder.Services.AddDispatchWorkers(builder.Configuration);
builder.Services.Configure<HostOptions>(o =>
{
    o.ShutdownTimeout = TimeSpan.FromSeconds(20); // graceful: finish in-flight ticks/messages, release leases
    o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost;
});

var otlp = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("dispatchos-workers", serviceVersion: "1.0.0"))
    .WithTracing(t =>
    {
        t.AddNpgsql().AddSource(DispatchMetrics.Name);
        if (otlp) t.AddOtlpExporter();
    })
    .WithMetrics(m =>
    {
        m.AddRuntimeInstrumentation().AddMeter(DispatchMetrics.Name, "Npgsql");
        if (otlp) m.AddOtlpExporter();
    });

await builder.Build().RunAsync();
