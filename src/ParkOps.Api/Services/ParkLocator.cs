using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

/// <summary>Resolves which park (if any) contains a reported location.</summary>
public sealed class ParkLocator(ParkOpsDbContext db, IMemoryCache cache)
{
    private const string CacheKey = "parks:geofences";

    public async Task<int?> FindParkIdAsync(GeoPoint point, CancellationToken ct)
    {
        var fences = await cache.GetOrCreateAsync(CacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            var parks = await db.Parks.AsNoTracking().ToListAsync(ct);
            return parks.Select(p => (p.Id, Boundary: p.Boundary)).ToList();
        }) ?? [];

        foreach (var (id, boundary) in fences)
        {
            if (GeoMath.Contains(boundary, point)) return id;
        }
        return null;
    }
}
