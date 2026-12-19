using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

public sealed class AssetOptions
{
    public const string Section = "Assets";

    /// <summary>A report this close to a matching asset is linked to it automatically.</summary>
    public double AutoLinkRadiusMeters { get; set; } = 30;

    /// <summary>This many failures inside the window flags an asset for replacement review.</summary>
    public int ReplacementFailureThreshold { get; set; } = 3;
    public int ReplacementWindowDays { get; set; } = 180;
}

/// <summary>Finds the asset a new report is most likely about.</summary>
public sealed class AssetLinker(ParkOpsDbContext db, IOptions<AssetOptions> options)
{
    public async Task<Asset?> FindAsync(IssueCategory category, GeoPoint point, CancellationToken ct)
    {
        var kinds = Asset.KindsFor(category);
        if (kinds.Count == 0) return null;

        var radius = options.Value.AutoLinkRadiusMeters;
        // Bounding-box prefilter in SQL, exact distance in memory.
        var dLat = radius / 111_320.0;
        var dLon = radius / (111_320.0 * Math.Cos(point.Latitude * Math.PI / 180));
        var candidates = await db.Assets.AsNoTracking()
            .Where(a => a.Active && kinds.Contains(a.Kind)
                        && a.Latitude >= point.Latitude - dLat && a.Latitude <= point.Latitude + dLat
                        && a.Longitude >= point.Longitude - dLon && a.Longitude <= point.Longitude + dLon)
            .ToListAsync(ct);

        var primary = Asset.PrimaryKindFor(category);
        return candidates
            .Select(a => (Asset: a, Meters: GeoMath.HaversineMeters(point, a.Location)))
            .Where(x => x.Meters <= radius)
            .OrderBy(x => x.Asset.Kind == primary ? 0 : 1)
            .ThenBy(x => x.Meters)
            .Select(x => x.Asset)
            .FirstOrDefault();
    }
}

public sealed record AssetReliability(
    int FailuresLast365Days,
    int FailuresInReplacementWindow,
    int OpenNow,
    DateTime? LastFailureAtUtc,
    double? MeanDaysBetweenFailures,
    bool ReplacementCandidate);

/// <summary>
/// Reliability metrics from linked reports. A "failure" is a resident report (not preventive
/// work) that wasn't rejected; duplicates are already merged into one request.
/// </summary>
public sealed class AssetReliabilityService(ParkOpsDbContext db, IOptions<AssetOptions> options,
    [FromKeyedServices(Clocks.Domain)] TimeProvider clock)
{
    public async Task<Dictionary<int, AssetReliability>> ForAssetsAsync(IReadOnlyCollection<int> assetIds, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var since = now.AddDays(-365);
        var rows = await db.ServiceRequests.AsNoTracking()
            .Where(r => r.AssetId != null && assetIds.Contains(r.AssetId.Value)
                        && r.Source == RequestSource.Resident
                        && r.DuplicateOfId == null
                        && r.Status != RequestStatus.Rejected && r.Status != RequestStatus.Duplicate
                        && r.CreatedAtUtc >= since)
            .Select(r => new { AssetId = r.AssetId!.Value, r.CreatedAtUtc, r.Status })
            .ToListAsync(ct);

        var byAsset = rows.GroupBy(r => r.AssetId).ToDictionary(g => g.Key, g => g.ToList());
        return assetIds.ToDictionary(id => id, id =>
            Compute(byAsset.TryGetValue(id, out var list)
                ? list.Select(x => (x.CreatedAtUtc, IsOpen: ServiceRequest.OpenStatuses.Contains(x.Status))).ToList()
                : [], now));
    }

    internal AssetReliability Compute(List<(DateTime CreatedAtUtc, bool IsOpen)> failures, DateTime now)
    {
        var o = options.Value;
        var ordered = failures.OrderBy(f => f.CreatedAtUtc).ToList();
        double? mean = null;
        if (ordered.Count >= 2)
            mean = Math.Round((ordered[^1].CreatedAtUtc - ordered[0].CreatedAtUtc).TotalDays / (ordered.Count - 1), 1);
        var inWindow = ordered.Count(f => f.CreatedAtUtc >= now.AddDays(-o.ReplacementWindowDays));
        DateTime? last = ordered.Count > 0 ? ordered[^1].CreatedAtUtc : null;
        return new AssetReliability(ordered.Count, inWindow, ordered.Count(f => f.IsOpen), last, mean,
            ReplacementCandidate: inWindow >= o.ReplacementFailureThreshold);
    }
}
