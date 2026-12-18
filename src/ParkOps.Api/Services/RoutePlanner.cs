using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkOps.Api.Contracts;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;
using ParkOps.Api.Infrastructure;

namespace ParkOps.Api.Services;

/// <summary>
/// Builds a crew's daily route. Delegates to the Go dispatcher for optimization and
/// degrades to a local greedy plan if the dispatcher is unavailable, so field crews
/// always get a work list.
/// </summary>
public sealed class RoutePlanner(
    ParkOpsDbContext db,
    DispatchClient dispatcher,
    IOptions<DispatcherOptions> options,
    [FromKeyedServices(Clocks.Domain)] TimeProvider clock,
    ILogger<RoutePlanner> logger)
{
    private readonly DispatcherOptions _o = options.Value;

    public async Task<CrewRouteDto> PlanAsync(int crewId, DateTime? startAtUtc, CancellationToken ct)
    {
        var crew = await db.Crews.AsNoTracking().FirstOrDefaultAsync(c => c.Id == crewId, ct)
                   ?? throw DomainException.NotFound("Crew");

        var work = await db.ServiceRequests.AsNoTracking()
            .Include(r => r.Park)
            .Where(r => r.AssignedCrewId == crewId &&
                        (r.Status == RequestStatus.Assigned || r.Status == RequestStatus.InProgress))
            .ToListAsync(ct);

        var start = startAtUtc ?? clock.GetUtcNow().UtcDateTime;
        var byId = work.ToDictionary(r => r.Id.ToString("N"));

        var request = new RouteRequest(
            new LatLon(crew.DepotLatitude, crew.DepotLongitude),
            start,
            crew.ShiftMinutes,
            _o.AverageSpeedKmh,
            ReturnToDepot: true,
            work.Select(r => new RouteStopInput(
                r.Id.ToString("N"), r.Latitude, r.Longitude, r.PriorityScore,
                ServiceMinutes(r.Category), r.SlaDueAtUtc)).ToList());

        RoutePlan plan;
        string source;
        if (work.Count == 0)
        {
            plan = new RoutePlan([], [], 0, 0, 0, "empty");
            source = "none";
        }
        else
        {
            try
            {
                plan = await dispatcher.OptimizeRouteAsync(request, ct);
                source = "dispatcher";
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException
                                          or Polly.CircuitBreaker.BrokenCircuitException or Polly.Timeout.TimeoutRejectedException)
            {
                logger.LogWarning(e, "Dispatcher unavailable; using local fallback plan for crew {CrewId}", crewId);
                plan = FallbackPlanner.Plan(request);
                source = "fallback";
            }
        }

        var stops = plan.Stops
            .Where(s => byId.ContainsKey(s.Id))
            .Select(s =>
            {
                var r = byId[s.Id];
                return new CrewRouteStopDto(s.Sequence, r.TrackingCode, r.Category.ToString(), r.Park?.Name,
                    r.Latitude, r.Longitude, r.PriorityScore, s.ArriveAt, s.DepartAt, r.SlaDueAtUtc, s.Late);
            })
            .ToList();
        var deferred = plan.Dropped
            .Where(d => byId.ContainsKey(d.Id))
            .Select(d => new CrewRouteDroppedDto(byId[d.Id].TrackingCode, d.Reason))
            .ToList();

        return new CrewRouteDto(crew.Id, crew.Name, source, plan.TotalKm, plan.TotalMinutes, plan.LateCount, stops, deferred);
    }

    /// <summary>Rough on-site time by job type, used for scheduling.</summary>
    internal int ServiceMinutes(IssueCategory c) => c switch
    {
        IssueCategory.FallenTree => 120,
        IssueCategory.BrokenPlayEquipment => 90,
        IssueCategory.TrailDamage => 90,
        IssueCategory.Irrigation => 60,
        IssueCategory.Lighting => 45,
        IssueCategory.Restroom => 45,
        IssueCategory.Graffiti => 40,
        IssueCategory.Litter => 15,
        _ => _o.DefaultServiceMinutes
    };
}

/// <summary>
/// Local degraded-mode planner: highest priority first, then nearest neighbour among
/// equal priorities, stopping when the shift is full.
/// </summary>
internal static class FallbackPlanner
{
    public static RoutePlan Plan(RouteRequest req)
    {
        var remaining = req.Stops.ToList();
        var pos = new Domain.GeoPoint(req.Depot.Lat, req.Depot.Lon);
        var clock = req.StartAt;
        var shiftEnd = req.StartAt.AddMinutes(req.ShiftMinutes);
        var stops = new List<PlannedStop>();
        var dropped = new List<DroppedStop>();
        double totalKm = 0;

        while (remaining.Count > 0)
        {
            var here = pos;
            var next = remaining
                .OrderByDescending(s => s.Priority / 10) // bucket priorities so distance matters within a band
                .ThenBy(s => GeoMath.HaversineMeters(here, new(s.Lat, s.Lon)))
                .First();
            remaining.Remove(next);

            var km = GeoMath.HaversineMeters(pos, new(next.Lat, next.Lon)) / 1000.0;
            var arrive = clock.AddMinutes(km / req.SpeedKmh * 60);
            var depart = arrive.AddMinutes(next.ServiceMinutes);
            if (depart > shiftEnd)
            {
                dropped.Add(new DroppedStop(next.Id, "exceeds_shift"));
                continue;
            }

            totalKm += km;
            stops.Add(new PlannedStop(next.Id, stops.Count + 1, arrive, depart, Math.Round(km, 3),
                next.DueAt is { } due && arrive > due));
            clock = depart;
            pos = new(next.Lat, next.Lon);
        }

        if (req.ReturnToDepot && stops.Count > 0)
        {
            var back = GeoMath.HaversineMeters(pos, new(req.Depot.Lat, req.Depot.Lon)) / 1000.0;
            totalKm += back;
            clock = clock.AddMinutes(back / req.SpeedKmh * 60);
        }

        return new RoutePlan(stops, dropped, Math.Round(totalKm, 3), Math.Round((clock - req.StartAt).TotalMinutes, 1),
            stops.Count(s => s.Late), "fallback-greedy");
    }
}
