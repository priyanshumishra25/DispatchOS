using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using DispatchOS.Api.Endpoints;
using DispatchOS.Api.Infrastructure;
using DispatchOS.Api.Realtime;
using DispatchOS.Application;
using DispatchOS.Application.Common;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Seeding;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var env = builder.Environment;

// ---- Logging: structured JSON with scopes (correlation ids); no request bodies or credentials are logged.
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.IncludeScopes = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
    o.UseUtcTimestamp = true;
});

// ---- Application modules
builder.Services.AddDispatchApplication(config);
builder.Services.AddScoped<DevelopmentSeeder>();
builder.Services.AddSingleton<RequestContextAccessor>();
if (config.GetValue("Workers:Enabled", true)) builder.Services.AddDispatchWorkers(config);

builder.Services.AddDispatchIdentity(env);
// Key ring in PostgreSQL so auth cookies stay valid across restarts and replicas.
builder.Services.AddDataProtection().PersistKeysToDbContext<DispatchDbContext>().SetApplicationName("DispatchOS");
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict; // numbers are numbers in the contract
});
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    ctx.ProblemDetails.Extensions["traceId"] = System.Diagnostics.Activity.Current?.TraceId.ToString();
    if (ctx.HttpContext.Response.Headers.TryGetValue(CorrelationMiddleware.Header, out var cid))
        ctx.ProblemDetails.Extensions["correlationId"] = cid.ToString();
});
builder.Services.AddExceptionHandler<ProblemExceptionHandler>();

// ---- Real-time
builder.Services.AddSignalR(o =>
{
    o.EnableDetailedErrors = env.IsDevelopment();
    o.MaximumReceiveMessageSize = 32 * 1024;
}).AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<ConnectionRegistry>();
builder.Services.AddSingleton<RealtimeRelay>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RealtimeRelay>());

// ---- Security: rate limiting on sensitive endpoints, CORS only for explicitly configured origins.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = config.GetValue("RateLimiting:AuthPermitsPerMinute", 10),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));
    o.OnRejected = async (ctx, ct) =>
    {
        await Results.Problem(title: "Too many requests", statusCode: 429,
            extensions: new Dictionary<string, object?> { ["code"] = "rate_limit.exceeded" }).ExecuteAsync(ctx.HttpContext);
    };
});
var corsOrigins = config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (corsOrigins.Length > 0)
        p.WithOrigins(corsOrigins).AllowCredentials().AllowAnyHeader().WithMethods("GET", "POST", "PUT", "DELETE");
}));
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear(); // behind the bundled reverse proxy / Azure front end
    o.KnownProxies.Clear();
});

// ---- OpenAPI
builder.Services.AddOpenApi("v1", o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info.Title = "DispatchOS API";
    doc.Info.Version = "v1";
    doc.Info.Description = "Real-time logistics operations API. Cookie-authenticated; unsafe requests require the X-XSRF-TOKEN header.";
    return Task.CompletedTask;
}));

// ---- Health
builder.Services.AddHealthChecks()
    .AddNpgSql(config.GetConnectionString("Postgres")!, name: "postgres", tags: ["ready"]);

// ---- OpenTelemetry (exports via OTLP when OTEL_EXPORTER_OTLP_ENDPOINT is set)
var otlp = !string.IsNullOrWhiteSpace(config["OTEL_EXPORTER_OTLP_ENDPOINT"]);
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("dispatchos-api", serviceVersion: "1.0.0"))
    .WithTracing(t =>
    {
        t.AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"))
         .AddHttpClientInstrumentation()
         .AddNpgsql()
         .AddSource(DispatchMetrics.Name);
        if (otlp) t.AddOtlpExporter();
    })
    .WithMetrics(m =>
    {
        m.AddAspNetCoreInstrumentation()
         .AddRuntimeInstrumentation()
         .AddMeter(DispatchMetrics.Name, "Npgsql", "Microsoft.AspNetCore.Server.Kestrel", "Microsoft.AspNetCore.Http.Connections");
        if (otlp) m.AddOtlpExporter();
    });

var app = builder.Build();

// ---- Database migration + development seed (explicit opt-in via configuration)
if (config.GetValue("Database:MigrateOnStartup", false))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<DispatchDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<DevelopmentSeeder>().SeedAsync(CancellationToken.None);
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!env.IsDevelopment()) app.UseHsts();
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next();
});
app.UseMiddleware<CorrelationMiddleware>();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<RequestContextMiddleware>();
app.UseAuthorization();
app.UseMiddleware<CsrfMiddleware>();

if (config.GetValue("OpenApi:Enabled", env.IsDevelopment()))
{
    app.MapOpenApi("/openapi/{documentName}.json").AllowAnonymous();
    app.MapScalarApiReference("/docs", o => o.WithTitle("DispatchOS API")).AllowAnonymous();
}

app.MapHealthEndpoints();
app.MapAuthEndpoints();
app.MapOperationsEndpoints();
app.MapHub<OperationsHub>(OperationsHub.Path);

await app.RunAsync();

/// <summary>Entry point marker for WebApplicationFactory in integration tests.</summary>
public partial class Program;
