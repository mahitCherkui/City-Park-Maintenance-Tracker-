using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkOps.Api.Contracts;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;
using ParkOps.Api.Infrastructure;

namespace ParkOps.Api.Services;

/// <summary>
/// Ranks the crews that are equipped for a request so a supervisor can assign in one click.
/// <para>
/// Score (0-100) = proximity (40) + spare capacity (40) + route synergy (20):
/// proximity decays with the distance from the crew's nearest anchor (depot or an already
/// assigned job, since the job can be slotted into the existing route); capacity is the share of
/// today's shift not yet committed to assigned work; synergy rewards crews already working nearby.
/// </para>
/// </summary>
public sealed class CrewRecommender(ParkOpsDbContext db, IOptions<DispatcherOptions> options)
{
    internal const double ProximityWeight = 40;
    internal const double CapacityWeight = 40;
    internal const double SynergyWeight = 20;
    internal const double ProximityScaleKm = 3;
    internal const double SynergyRadiusKm = 1;

    public async Task<IReadOnlyList<CrewSuggestionDto>> SuggestAsync(Guid requestId, CancellationToken ct)
    {
        var request = await db.ServiceRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId, ct)
                      ?? throw DomainException.NotFound("Request");

        var crews = (await db.Crews.AsNoTracking().Where(c => c.Active).ToListAsync(ct))
            .Where(c => c.Skills.Contains(request.Category))
            .ToList();
        if (crews.Count == 0) return [];

        var crewIds = crews.Select(c => c.Id).ToList();
        var workload = (await db.ServiceRequests.AsNoTracking()
                .Where(r => r.AssignedCrewId != null && crewIds.Contains(r.AssignedCrewId.Value)
                            && (r.Status == RequestStatus.Assigned || r.Status == RequestStatus.InProgress)
                            && r.Id != requestId)
                .Select(r => new { CrewId = r.AssignedCrewId!.Value, r.Category, r.Latitude, r.Longitude })
                .ToListAsync(ct))
            .GroupBy(w => w.CrewId)
            .ToDictionary(g => g.Key, g => g.Select(w => new AssignedJob(w.Category, new GeoPoint(w.Latitude, w.Longitude))).ToList());

        return crews
            .Select(c => Score(c, request, workload.GetValueOrDefault(c.Id) ?? [], options.Value.DefaultServiceMinutes))
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.DistanceKm)
            .ToList();
    }

    internal sealed record AssignedJob(IssueCategory Category, GeoPoint Location);

    internal static CrewSuggestionDto Score(Crew crew, ServiceRequest request, IReadOnlyList<AssignedJob> jobs, int defaultMinutes)
    {
        var target = request.Location;
        var depotKm = GeoMath.HaversineMeters(crew.Depot, target) / 1000;
        var nearestJobKm = jobs.Count == 0 ? double.PositiveInfinity : jobs.Min(j => GeoMath.HaversineMeters(j.Location, target) / 1000);
        var anchorKm = Math.Min(depotKm, nearestJobKm);

        var committed = jobs.Sum(j => JobEstimates.Minutes(j.Category, defaultMinutes));
        var needed = JobEstimates.Minutes(request.Category, defaultMinutes);
        var spareShare = Math.Clamp(1 - (double)committed / Math.Max(1, crew.ShiftMinutes), 0, 1);
        var nearbyJobs = jobs.Count(j => GeoMath.HaversineMeters(j.Location, target) / 1000 <= SynergyRadiusKm);

        var proximity = ProximityWeight * Math.Exp(-anchorKm / ProximityScaleKm);
        var capacity = CapacityWeight * spareShare;
        var synergy = SynergyWeight * Math.Min(1, nearbyJobs / 2.0);

        var reasons = new List<string>
        {
            nearestJobKm < depotKm
                ? $"{nearestJobKm:0.0} km from a job already on their route"
                : $"{depotKm:0.0} km from depot",
            $"{committed} of {crew.ShiftMinutes} shift minutes committed ({jobs.Count} open job(s))",
        };
        if (nearbyJobs > 0) reasons.Add($"{nearbyJobs} other job(s) within {SynergyRadiusKm:0} km");
        var fitsToday = committed + needed <= crew.ShiftMinutes;
        if (!fitsToday) reasons.Add("Over capacity today: likely deferred to tomorrow");

        return new CrewSuggestionDto(
            crew.Id, crew.Name,
            Math.Round(proximity + capacity + synergy, 1),
            Math.Round(anchorKm, 2),
            jobs.Count, committed, crew.ShiftMinutes, fitsToday, reasons);
    }
}
