using DispatchOS.Api.Infrastructure;
using DispatchOS.Application.Common;
using DispatchOS.Application.Features.Alerts;
using DispatchOS.Application.Features.Analytics;
using DispatchOS.Application.Features.Audit;
using DispatchOS.Application.Features.Dispatch;
using DispatchOS.Application.Features.Fleet;
using DispatchOS.Application.Features.Orders;
using DispatchOS.Application.Features.Realtime;
using DispatchOS.Application.Features.Simulation;
using DispatchOS.Application.Features.Tracking;
using DispatchOS.Application.Identity;
using DispatchOS.Application.Persistence;
using DispatchOS.Application.Realtime;
using DispatchOS.Domain.Alerts;
using DispatchOS.Domain.Common;
using DispatchOS.Domain.Dispatch;
using DispatchOS.Domain.Fleet;
using DispatchOS.Domain.Orders;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DispatchOS.Api.Endpoints;

/// <summary>
/// Thin HTTP adapters: bind, validate, authorise, delegate to an application service, return a DTO.
/// No business rules live here.
/// </summary>
public sealed record ZoneDto(string Name, double Latitude, double Longitude, double RadiusKm, IReadOnlyList<string> Streets);

public static class OperationsEndpoints
{
    public static void MapOperationsEndpoints(this IEndpointRouteBuilder app)
    {
        MapOrders(app);
        MapDispatch(app);
        MapDrivers(app);
        MapVehicles(app);
        MapTracking(app);
        MapInsights(app);
        MapSimulations(app);
        MapRealtime(app);
    }

    private static void MapOrders(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/orders").WithTags("Orders").RequireAuthorization(Policies.CanView);

        g.MapGet("/", ([AsParameters] OrderListQuery q, OrderService s, CancellationToken ct) => s.ListAsync(q, ct))
            .WithSummary("List orders with filtering, search, sorting and pagination.");

        g.MapGet("/{id:guid}", (Guid id, OrderService s, CancellationToken ct) => s.GetAsync(id, ct))
            .WithSummary("Order detail: status, assignment history, audit timeline and allowed actions.")
            .ProducesProblem(404);

        g.MapPost("/", (CreateOrderRequest r, HttpContext http, OrderService s) =>
                Idempotent.RunAsync(http, r, 201, async ct => await s.CreateAsync(r, ct)))
            .RequireAuthorization(Policies.CanDispatch)
            .Validate<CreateOrderRequest>()
            .Produces<OrderSummaryDto>(201).ProducesProblem(409).ProducesProblem(422)
            .WithSummary("Create an order. Supports the Idempotency-Key header.");

        g.MapPost("/{id:guid}/transitions", (Guid id, OrderTransitionRequest r, HttpContext http, OrderService s) =>
                Idempotent.RunAsync(http, new { id, r }, 200, async ct => await s.TransitionAsync(id, r, ct)))
            .RequireAuthorization(Policies.CanOperate)
            .Validate<OrderTransitionRequest>()
            .Produces<OrderSummaryDto>().ProducesProblem(404).ProducesProblem(409).ProducesProblem(422)
            .WithSummary("Apply a lifecycle action (StartPickup, ConfirmPickup, StartTransit, Deliver, Fail, Cancel, Release, Requeue).");

        g.MapPost("/{id:guid}/reassign", (Guid id, ReassignOrderRequest r, HttpContext http, AssignmentService s) =>
                Idempotent.RunAsync(http, new { id, r }, 200, async ct => await s.ReassignAsync(id, r, ct)))
            .RequireAuthorization(Policies.CanDispatch)
            .Validate<ReassignOrderRequest>()
            .Produces<AssignmentResultDto>().ProducesProblem(409)
            .WithSummary("Atomically move an order (not yet picked up) to another driver.");
    }

    private static void MapDispatch(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/assignments", (AssignOrderRequest r, HttpContext http, AssignmentService s) =>
                Idempotent.RunAsync(http, r, 201, async ct => await s.AssignAsync(r, AssignmentMethod.Manual, ct)))
            .WithTags("Dispatch")
            .RequireAuthorization(Policies.CanDispatch)
            .Validate<AssignOrderRequest>()
            .Produces<AssignmentResultDto>(201).ProducesProblem(404).ProducesProblem(409).ProducesProblem(422)
            .WithSummary("Manually assign a pending order. Requires the order's current version; returns 409 on any conflict.");

        var g = app.MapGroup("/api/v1/dispatch").WithTags("Dispatch").RequireAuthorization(Policies.CanView);

        g.MapGet("/recommendations/{orderId:guid}", (Guid orderId, DispatchStrategyKind? strategy, AssignmentService s, CancellationToken ct) =>
                s.RecommendAsync(orderId, strategy ?? DispatchStrategyKind.Weighted, ct))
            .WithSummary("Explainable ranking of drivers for an order (no changes are made).");

        g.MapPost("/auto-assign", (AutoAssignRequest r, HttpContext http, AssignmentService s) =>
                Idempotent.RunAsync(http, r, 201, async ct => await s.AutoAssignAsync(r, AssignmentMethod.Automatic, ct)))
            .RequireAuthorization(Policies.CanDispatch)
            .Produces<AssignmentResultDto>(201).ProducesProblem(409);

        g.MapPost("/auto-dispatch", (AutoDispatchBatchRequest r, AssignmentService s, CancellationToken ct) =>
                s.AutoDispatchPendingAsync(r, AssignmentMethod.Automatic, null, ct))
            .RequireAuthorization(Policies.CanDispatch)
            .Validate<AutoDispatchBatchRequest>()
            .WithSummary("Plan and apply assignments for pending orders; each is applied in its own transaction.");

        g.MapPost("/strategies/compare", (StrategyComparisonRequest r, CancellationToken ct) =>
                SimulationService.CompareStrategiesAsync(r.Scenario, r.Seed, r.Ticks, ct))
            .Validate<StrategyComparisonRequest>()
            .WithSummary("Run the deterministic simulator offline once per strategy on identical demand and compare outcomes.");
    }

    private static void MapDrivers(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/drivers").WithTags("Drivers").RequireAuthorization(Policies.CanView);
        g.MapGet("/", ([AsParameters] DriverListQuery q, DriverService s, CancellationToken ct) => s.ListAsync(q, ct));
        g.MapGet("/{id:guid}", (Guid id, DriverService s, CancellationToken ct) => s.GetAsync(id, ct)).ProducesProblem(404);
        g.MapPost("/", async (CreateDriverRequest r, DriverService s, CancellationToken ct) =>
                TypedResults.Created("/api/v1/drivers", await s.CreateAsync(r, ct)))
            .RequireAuthorization(Policies.CanAdminister).Validate<CreateDriverRequest>();
        g.MapPut("/{id:guid}", (Guid id, UpdateDriverRequest r, DriverService s, CancellationToken ct) => s.UpdateAsync(id, r, ct))
            .RequireAuthorization(Policies.CanAdminister).Validate<UpdateDriverRequest>();
        g.MapPost("/{id:guid}/duty-status", (Guid id, SetDutyStatusRequest r, DriverService s, CancellationToken ct) => s.SetDutyStatusAsync(id, r, ct))
            .RequireAuthorization(Policies.CanDispatch).Validate<SetDutyStatusRequest>()
            .WithSummary("Start/end shift or mark unavailable (releases un-picked-up work for reassignment).");
        g.MapPut("/{id:guid}/vehicle", (Guid id, AssignVehicleRequest r, DriverService s, CancellationToken ct) => s.AssignVehicleAsync(id, r, ct))
            .RequireAuthorization(Policies.CanDispatch);
        g.MapGet("/{id:guid}/locations", (Guid id, DateTimeOffset? from, DateTimeOffset? to, int? limit, TrackingService s, CancellationToken ct) =>
            s.HistoryAsync(id, from, to, limit, ct)).WithTags("Tracking");
    }

    private static void MapVehicles(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/vehicles").WithTags("Vehicles").RequireAuthorization(Policies.CanView);
        g.MapGet("/", (VehicleStatus? status, VehicleType? type, string? search, int? page, int? pageSize, VehicleService s, CancellationToken ct) =>
            s.ListAsync(status, type, search, page, pageSize, ct));
        g.MapPost("/", async (CreateVehicleRequest r, VehicleService s, CancellationToken ct) =>
                TypedResults.Created("/api/v1/vehicles", await s.CreateAsync(r, ct)))
            .RequireAuthorization(Policies.CanAdminister).Validate<CreateVehicleRequest>();
        g.MapPut("/{id:guid}", (Guid id, UpdateVehicleRequest r, VehicleService s, CancellationToken ct) => s.UpdateAsync(id, r, ct))
            .RequireAuthorization(Policies.CanAdminister).Validate<UpdateVehicleRequest>();
        g.MapPost("/{id:guid}/status", (Guid id, SetVehicleStatusRequest r, VehicleService s, CancellationToken ct) => s.SetStatusAsync(id, r, ct))
            .RequireAuthorization(Policies.CanDispatch);
    }

    private static void MapTracking(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/tracking/locations", async Task<IResult> (ReportLocationsRequest r, RequestContext ctx,
                DispatchDbContext db, TrackingService s, CancellationToken ct) =>
            {
                // Drivers may only report their own position; administrators may report for any driver (device gateways).
                if (!ctx.IsInRole(Roles.Administrator))
                {
                    var own = await db.Drivers.Where(d => d.UserId == ctx.UserId).Select(d => (Guid?)d.Id).SingleOrDefaultAsync(ct);
                    if (own is null || r.Locations.Any(l => l.DriverId != own))
                        throw new DomainException("tracking.forbidden", "Drivers can only report their own location.");
                }
                var updated = await s.ReportAsync(r.Locations, TrackingSources.Device, persistHistory: true, ct);
                return TypedResults.Ok(new { accepted = r.Locations.Count, updated });
            })
            .WithTags("Tracking")
            .RequireAuthorization(Policies.CanOperate);
    }

    private static void MapInsights(IEndpointRouteBuilder app)
    {
        var a = app.MapGroup("/api/v1/analytics").WithTags("Analytics").RequireAuthorization(Policies.CanView);
        a.MapGet("/overview", (int? windowHours, AnalyticsService s, CancellationToken ct) => s.OverviewAsync(windowHours, ct));
        a.MapGet("/trends", (DateTimeOffset? from, DateTimeOffset? to, string? bucket, string? timeZone, AnalyticsService s, CancellationToken ct) =>
            s.TrendsAsync(from, to, bucket, timeZone, ct));
        a.MapGet("/orders-by-status", (DateTimeOffset? createdFrom, AnalyticsService s, CancellationToken ct) => s.OrdersByStatusAsync(createdFrom, ct));
        a.MapGet("/utilisation", (DateTimeOffset? from, DateTimeOffset? to, AnalyticsService s, CancellationToken ct) => s.UtilisationAsync(from, to, ct));

        app.MapGet("/api/v1/audit", ([AsParameters] AuditQuery q, AuditService s, CancellationToken ct) => s.ListAsync(q, ct))
            .WithTags("Audit").RequireAuthorization(Policies.CanView);

        var al = app.MapGroup("/api/v1/alerts").WithTags("Alerts").RequireAuthorization(Policies.CanView);
        al.MapGet("/", (bool? open, AlertSeverity? severity, int? page, int? pageSize, AlertService s, CancellationToken ct) =>
            s.ListAsync(open, severity, page, pageSize, ct));
        al.MapPost("/{id:guid}/acknowledge", (Guid id, AlertService s, CancellationToken ct) => s.AcknowledgeAsync(id, ct))
            .RequireAuthorization(Policies.CanDispatch);
    }

    private static void MapSimulations(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/reference/zones", () => Domain.Simulation.SydneyGeography.Zones
                .Select(z => new ZoneDto(z.Name, z.Centre.Latitude, z.Centre.Longitude, z.RadiusKm, z.Streets)).ToList())
            .WithTags("Reference").RequireAuthorization(Policies.CanView)
            .WithSummary("Operational zones of the default Sydney region (used by the simulator and order forms).");

        var g = app.MapGroup("/api/v1/simulations").WithTags("Simulation").RequireAuthorization(Policies.CanView);
        g.MapGet("/scenarios", () => SimulationService.Scenarios());
        g.MapGet("/current", async Task<IResult> (SimulationService s, CancellationToken ct) =>
            await s.StatusAsync(ct) is { } status ? TypedResults.Ok(status) : TypedResults.NoContent())
            .Produces<SimulationStatusDto>();

        var control = g.MapGroup("").RequireAuthorization(Policies.CanDispatch);
        control.MapPost("/start", (StartSimulationRequest r, SimulationService s, CancellationToken ct) => s.StartAsync(r, ct))
            .Validate<StartSimulationRequest>()
            .WithSummary("Start a scenario. Replaces the previous simulated dataset; real data is never touched.");
        control.MapPost("/pause", (SimulationService s, CancellationToken ct) => s.PauseAsync(ct));
        control.MapPost("/resume", (SimulationService s, CancellationToken ct) => s.ResumeAsync(ct));
        control.MapPost("/stop", (SimulationService s, CancellationToken ct) => s.StopAsync(ct));
        control.MapPost("/speed", (ChangeSpeedRequest r, SimulationService s, CancellationToken ct) => s.ChangeSpeedAsync(r.Speed, ct))
            .Validate<ChangeSpeedRequest>();
        control.MapPost("/reset", async (SimulationService s, CancellationToken ct) => { await s.ResetAsync(ct); return TypedResults.NoContent(); })
            .WithSummary("Stop any live run and delete all simulated data for the organisation.");
    }

    private static void MapRealtime(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/realtime").WithTags("Realtime").RequireAuthorization(Policies.CanView);
        g.MapGet("/snapshot", (RealtimeService s, CancellationToken ct) => s.SnapshotAsync(ct))
            .WithSummary("Consistent operational snapshot with the stream sequence it reflects.");
        g.MapGet("/events", (long after, int? limit, RealtimeService s, CancellationToken ct) => s.EventsAfterAsync(after, limit, ct))
            .WithSummary("Events after a sequence number, for gap recovery. resetRequired=true means re-snapshot.");
    }
}
