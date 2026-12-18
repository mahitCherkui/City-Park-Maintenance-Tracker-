using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

/// <summary>
/// Finds an existing open request describing the same problem: same category,
/// within a small radius, reported recently. Uses an indexed bounding-box query
/// and then an exact haversine check.
/// </summary>
public sealed class DuplicateDetector(ParkOpsDbContext db, IOptions<DuplicateDetectionOptions> options, [FromKeyedServices(Clocks.Domain)] TimeProvider clock)
{
    private readonly DuplicateDetectionOptions _o = options.Value;

    public async Task<ServiceRequest?> FindAsync(IssueCategory category, GeoPoint point, CancellationToken ct)
    {
        var (dLat, dLon) = GeoMath.BoundingDeltas(point, _o.RadiusMeters);
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-_o.LookbackDays);

        var candidates = await db.ServiceRequests
            .Where(r => r.Category == category
                        && ServiceRequest.OpenStatuses.Contains(r.Status)
                        && r.DuplicateOfId == null
                        && r.CreatedAtUtc >= since
                        && r.Latitude >= point.Latitude - dLat && r.Latitude <= point.Latitude + dLat
                        && r.Longitude >= point.Longitude - dLon && r.Longitude <= point.Longitude + dLon)
            .ToListAsync(ct);

        return candidates
            .Select(r => (r, d: GeoMath.HaversineMeters(point, r.Location)))
            .Where(x => x.d <= _o.RadiusMeters)
            .OrderBy(x => x.d)
            .Select(x => x.r)
            .FirstOrDefault();
    }
}
