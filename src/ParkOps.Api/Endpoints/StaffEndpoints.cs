using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ParkOps.Api.Contracts;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Endpoints;

/// <summary>Authenticated endpoints for parks staff, crews and supervisors.</summary>
public static class StaffEndpoints
{
    public const string StaffPolicy = "staff";
    public const string SupervisorPolicy = "supervisor";

    public static RouteGroupBuilder MapStaffEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/staff").WithTags("Staff").RequireAuthorization(StaffPolicy);

        g.MapGet("/requests", (RequestService svc, CancellationToken ct,
                RequestStatus? status, IssueCategory? category, int? parkId, int? crewId, bool? breached,
                bool openOnly = true, int page = 1, int pageSize = 50) =>
                svc.SearchAsync(status, category, parkId, crewId, breached, openOnly, page, pageSize, ct))
            .WithName("SearchRequests")
            .WithSummary("Work queue, highest priority first.");

        g.MapGet("/requests/{id:guid}", (Guid id, RequestService svc, CancellationToken ct) => svc.GetStaffAsync(id, ct))
            .WithName("GetRequest");

        g.MapGet("/requests/{id:guid}/history", (Guid id, RequestService svc, CancellationToken ct) => svc.HistoryAsync(id, ct))
            .WithName("GetRequestHistory")
            .WithSummary("Full audit trail for a request.");

        g.MapPost("/requests/{id:guid}/status", (Guid id, ChangeStatusDto dto, RequestService svc, ClaimsPrincipal user, CancellationToken ct) =>
                svc.ChangeStatusAsync(id, dto, TokenService.ActorFrom(user), ct))
            .WithName("ChangeStatus")
            .WithSummary("Move a request through its lifecycle (e.g. InProgress, Resolved).")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        g.MapPost("/requests/{id:guid}/assign", (Guid id, AssignCrewDto dto, RequestService svc, ClaimsPrincipal user, CancellationToken ct) =>
                svc.AssignAsync(id, dto, TokenService.ActorFrom(user), ct))
            .RequireAuthorization(SupervisorPolicy)
            .WithName("AssignCrew")
            .WithSummary("Assign a request to a crew equipped for the job.");

        g.MapGet("/requests/{id:guid}/crew-suggestions", (Guid id, CrewRecommender recommender, CancellationToken ct) =>
                recommender.SuggestAsync(id, ct))
            .RequireAuthorization(SupervisorPolicy)
            .WithName("SuggestCrews")
            .WithSummary("Qualified crews ranked by proximity, spare capacity and route synergy.");

        g.MapGet("/crews", async (ParkOpsDbContext db, CancellationToken ct) =>
            {
                var load = await db.ServiceRequests.AsNoTracking()
                    .Where(r => r.AssignedCrewId != null && ServiceRequest.OpenStatuses.Contains(r.Status))
                    .GroupBy(r => r.AssignedCrewId!.Value)
                    .Select(x => new { CrewId = x.Key, Count = x.Count() })
                    .ToDictionaryAsync(x => x.CrewId, x => x.Count, ct);
                var crews = await db.Crews.AsNoTracking().Where(c => c.Active).OrderBy(c => c.Name).ToListAsync(ct);
                return crews.Select(c => new CrewDto(c.Id, c.Name, c.Skills.ToList(), c.DepotLatitude, c.DepotLongitude,
                    c.ShiftMinutes, load.GetValueOrDefault(c.Id))).ToList();
            })
            .WithName("ListCrews");

        g.MapGet("/crews/{crewId:int}/route", async (int crewId, DateTime? startAtUtc, RoutePlanner planner, ClaimsPrincipal user, CancellationToken ct) =>
            {
                var actor = TokenService.ActorFrom(user);
                if (!actor.IsSupervisor && actor.CrewId != crewId)
                    return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                        title: "Forbidden", detail: "Crew members can only view their own crew's route.");
                return Results.Ok(await planner.PlanAsync(crewId, startAtUtc, ct));
            })
            .WithName("PlanCrewRoute")
            .WithSummary("Optimized daily route for a crew's assigned work (Go dispatcher, with local fallback).")
            .Produces<CrewRouteDto>();

        g.MapGet("/notifications/health", (NotificationQueue queue, CancellationToken ct) => queue.HealthAsync(ct))
            .RequireAuthorization(SupervisorPolicy)
            .WithSummary("Resident notification delivery health (recipients masked)");

        g.MapGet("/analytics/summary", (AnalyticsService svc, CancellationToken ct) => svc.SummaryAsync(ct))
            .RequireAuthorization(SupervisorPolicy)
            .WithName("AnalyticsSummary")
            .WithSummary("Backlog, SLA compliance and time-to-resolve by category and park.");

        g.MapGet("/analytics/hotspots", (AnalyticsService svc, CancellationToken ct,
                IssueCategory? category, int days = 90, double epsMeters = 120, int minPoints = 3) =>
                svc.HotspotsAsync(days, category, Math.Clamp(epsMeters, 10, 2000), Math.Clamp(minPoints, 2, 50), ct))
            .RequireAuthorization(SupervisorPolicy)
            .WithName("Hotspots")
            .WithSummary("DBSCAN clusters of recurring problems, for capital planning.");

        return g;
    }
}
