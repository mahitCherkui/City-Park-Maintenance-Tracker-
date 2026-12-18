using System.ComponentModel.DataAnnotations.Schema;

namespace ParkOps.Api.Domain;

public class Crew
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Comma separated <see cref="IssueCategory"/> names this crew is equipped for.</summary>
    public string SkillsCsv { get; set; } = "";

    public double DepotLatitude { get; set; }
    public double DepotLongitude { get; set; }
    public int ShiftMinutes { get; set; } = 480;
    public bool Active { get; set; } = true;

    [NotMapped]
    public IReadOnlySet<IssueCategory> Skills
    {
        get => SkillsCsv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Enum.TryParse<IssueCategory>(s, out var c) ? (IssueCategory?)c : null)
            .Where(c => c.HasValue)
            .Select(c => c!.Value)
            .ToHashSet();
        set => SkillsCsv = string.Join(',', value.OrderBy(v => v));
    }

    [NotMapped]
    public GeoPoint Depot => new(DepotLatitude, DepotLongitude);
}
