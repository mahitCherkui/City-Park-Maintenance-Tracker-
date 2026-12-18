using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Tests;

public class GeoMathTests
{
    private static readonly IReadOnlyList<GeoPoint> Square =
        [new(40.0150, -105.2800), new(40.0150, -105.2700), new(40.0100, -105.2700), new(40.0100, -105.2800)];

    // L-shape: the notch at the bottom-right is outside.
    private static readonly IReadOnlyList<GeoPoint> LShape =
        [new(40.0080, -105.2750), new(40.0080, -105.2700), new(40.0065, -105.2700), new(40.0065, -105.2725), new(40.0050, -105.2725), new(40.0050, -105.2750)];

    [Fact]
    public void Haversine_one_degree_latitude_is_about_111km()
    {
        var d = GeoMath.HaversineMeters(new(40, -105), new(41, -105));
        Assert.InRange(d, 110_995, 111_395);
    }

    [Theory]
    [InlineData(40.0125, -105.2750, true)]
    [InlineData(40.0160, -105.2750, false)]
    [InlineData(40.0125, -105.2650, false)]
    public void Contains_square(double lat, double lon, bool expected) =>
        Assert.Equal(expected, GeoMath.Contains(Square, new(lat, lon)));

    [Theory]
    [InlineData(40.0070, -105.2740, true)]   // upper arm
    [InlineData(40.0055, -105.2740, true)]   // lower arm
    [InlineData(40.0055, -105.2710, false)]  // the notch
    public void Contains_concave_polygon(double lat, double lon, bool expected) =>
        Assert.Equal(expected, GeoMath.Contains(LShape, new(lat, lon)));

    [Fact]
    public void Bounding_deltas_cover_the_radius()
    {
        var center = new GeoPoint(40.01, -105.27);
        var (dLat, dLon) = GeoMath.BoundingDeltas(center, 100);
        Assert.True(GeoMath.HaversineMeters(center, new(center.Latitude + dLat, center.Longitude)) >= 99.5);
        Assert.True(GeoMath.HaversineMeters(center, new(center.Latitude, center.Longitude + dLon)) >= 99.5);
    }
}
