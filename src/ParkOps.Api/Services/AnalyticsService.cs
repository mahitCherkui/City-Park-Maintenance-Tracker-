using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using ParkOps.Api.Contracts;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

public sealed class AnalyticsService(ParkOpsDbContext db, DispatchClient dispatcher, [FromKeyedServices(Clocks.Domain)] TimeProvider clock, ILogger<AnalyticsService> logger)
{
    public async Task<AnalyticsSummaryDto> SummaryAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var since = now.AddDays(-30);

        // Project the narrow set of columns needed; SQLite aggregates over DateTime differences are
        // awkward to translate, so the final statistics are computed in memory.
        var open = await db.ServiceRequests.AsNoTracking()
            .Where(r => ServiceRequest.OpenStatuses.Contains(r.Status))
            .Select(r => new { r.Category, r.ParkId, ParkName = r.Park != null ? r.Park.Name : null, r.IsSafetyHazard, r.SlaBreached })
            .ToListAsync(ct);

        var resolved = await db.ServiceRequests.AsNoTracking()
            .Where(r => r.ResolvedAtUtc != null && r.ResolvedAtUtc >= since && r.DuplicateOfId == null)
            .Select(r => new { r.Category, r.CreatedAtUtc, ResolvedAtUtc = r.ResolvedAtUtc!.Value, r.SlaDueAtUtc })
            .ToListAsync(ct);

        var byCategory = Enum.GetValues<IssueCategory>()
            .Select(c =>
            {
                var res = resolved.Where(r => r.Category == c).ToList();
                return new CategoryStatsDto(
                    c.ToString(),
                    open.Count(o => o.Category == c),
                    res.Count,
                    Median(res.Select(r => (r.ResolvedAtUtc - r.CreatedAtUtc).TotalHours)),
                    res.Count == 0 ? null : Math.Round(100.0 * res.Count(r => r.ResolvedAtUtc <= r.SlaDueAtUtc) / res.Count, 1));
            })
            .Where(s => s.Open > 0 || s.ResolvedLast30Days > 0)
            .OrderByDescending(s => s.Open)
            .ToList();

        var byPark = open
            .Where(o => o.ParkId != null)
            .GroupBy(o => new { o.ParkId, o.ParkName })
            .Select(g => new ParkStatsDto(g.Key.ParkId!.Value, g.Key.ParkName ?? "", g.Count(),
                g.Count(x => x.IsSafetyHazard), g.Count(x => x.SlaBreached)))
            .OrderByDescending(p => p.Open)
            .ToList();

        return new AnalyticsSummaryDto(
            now,
            open.Count,
            open.Count(o => o.IsSafetyHazard),
            open.Count(o => o.SlaBreached),
            resolved.Count == 0 ? null : Math.Round(100.0 * resolved.Count(r => r.ResolvedAtUtc <= r.SlaDueAtUtc) / resolved.Count, 1),
            Median(resolved.Select(r => (r.ResolvedAtUtc - r.CreatedAtUtc).TotalHours)),
            byCategory,
            byPark);
    }

    /// <summary>
    /// Clusters the last <paramref name="days"/> of reports (weighted by priority and report count)
    /// to surface chronic problem areas for capital planning.
    /// </summary>
    public async Task<HotspotResponse> HotspotsAsync(int days, IssueCategory? category, double epsMeters, int minPoints, CancellationToken ct)
    {
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-Math.Clamp(days, 1, 365));
        var q = db.ServiceRequests.AsNoTracking().Where(r => r.CreatedAtUtc >= since && r.DuplicateOfId == null);
        if (category is { } c) q = q.Where(r => r.Category == c);

        var points = await q
            .Select(r => new HotspotPoint(r.TrackingCode, r.Latitude, r.Longitude, r.ReportCount * (1 + r.PriorityScore / 100.0)))
            .Take(20_000)
            .ToListAsync(ct);

        if (points.Count == 0) return new HotspotResponse([], 0);

        try
        {
            return await dispatcher.FindHotspotsAsync(new HotspotRequest(epsMeters, minPoints, points), ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException
                                      or Polly.CircuitBreaker.BrokenCircuitException or Polly.Timeout.TimeoutRejectedException)
        {
            logger.LogWarning(e, "Dispatcher unavailable for hotspot analysis");
            throw new Infrastructure.DomainException(StatusCodes.Status503ServiceUnavailable, "Dispatcher unavailable",
                "Hotspot analysis is temporarily unavailable. Try again shortly.");
        }
    }

    internal static double? Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToArray();
        if (v.Length == 0) return null;
        var mid = v.Length / 2;
        var m = v.Length % 2 == 0 ? (v[mid - 1] + v[mid]) / 2 : v[mid];
        return Math.Round(m, 1);
    }
}
