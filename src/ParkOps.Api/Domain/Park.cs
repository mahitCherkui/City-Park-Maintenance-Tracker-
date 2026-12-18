using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace ParkOps.Api.Domain;

public class Park
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string District { get; set; } = "";
    public double AreaAcres { get; set; }

    /// <summary>Boundary polygon stored as a JSON array of [lat, lon] pairs.</summary>
    public string BoundaryJson { get; set; } = "[]";

    [NotMapped]
    public IReadOnlyList<GeoPoint> Boundary
    {
        get => (JsonSerializer.Deserialize<double[][]>(BoundaryJson) ?? [])
            .Select(p => new GeoPoint(p[0], p[1]))
            .ToList();
        set => BoundaryJson = JsonSerializer.Serialize(value.Select(p => new[] { p.Latitude, p.Longitude }));
    }

    [NotMapped]
    public GeoPoint Centroid
    {
        get
        {
            var pts = Boundary;
            if (pts.Count == 0) return default;
            return new GeoPoint(pts.Average(p => p.Latitude), pts.Average(p => p.Longitude));
        }
    }
}
