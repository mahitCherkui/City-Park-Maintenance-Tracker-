using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

public static class GeoMath
{
    private const double EarthRadiusMeters = 6_371_008.8;

    /// <summary>Great-circle distance in meters.</summary>
    public static double HaversineMeters(GeoPoint a, GeoPoint b)
    {
        var dLat = ToRad(b.Latitude - a.Latitude);
        var dLon = ToRad(b.Longitude - a.Longitude);
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(ToRad(a.Latitude)) * Math.Cos(ToRad(b.Latitude)) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusMeters * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>Ray-casting point-in-polygon test. Adequate for park-sized polygons.</summary>
    public static bool Contains(IReadOnlyList<GeoPoint> polygon, GeoPoint p)
    {
        if (polygon.Count < 3) return false;
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var pi = polygon[i];
            var pj = polygon[j];
            var crosses = (pi.Latitude > p.Latitude) != (pj.Latitude > p.Latitude) &&
                          p.Longitude < (pj.Longitude - pi.Longitude) * (p.Latitude - pi.Latitude) /
                                        (pj.Latitude - pi.Latitude) + pi.Longitude;
            if (crosses) inside = !inside;
        }
        return inside;
    }

    /// <summary>
    /// Latitude/longitude deltas that bound a circle of <paramref name="radiusMeters"/>,
    /// used to pre-filter candidates with an indexed range query before exact distance checks.
    /// </summary>
    public static (double dLat, double dLon) BoundingDeltas(GeoPoint center, double radiusMeters)
    {
        var dLat = radiusMeters / 111_320.0;
        var cos = Math.Max(0.01, Math.Cos(ToRad(center.Latitude)));
        var dLon = radiusMeters / (111_320.0 * cos);
        return (dLat, dLon);
    }

    private static double ToRad(double deg) => deg * Math.PI / 180.0;
}
