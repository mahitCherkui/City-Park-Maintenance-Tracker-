namespace ParkOps.Api.Domain;

public enum AssetKind
{
    PlayStructure,
    LightPole,
    Restroom,
    IrrigationController,
    DrinkingFountain,
    Bench,
    TrailSegment,
    Other
}

/// <summary>
/// A physical thing the department maintains. Linking reports to assets turns individual
/// complaints into a failure history, which shows what to repair and what to replace.
/// </summary>
public class Asset
{
    public int Id { get; set; }
    public int ParkId { get; set; }
    public Park? Park { get; set; }

    public AssetKind Kind { get; set; }

    /// <summary>Field tag painted or stamped on the asset, e.g. "RP-L07". Unique.</summary>
    public string Tag { get; set; } = "";
    public string Name { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateOnly? InstalledOn { get; set; }
    public bool Active { get; set; } = true;
    public DateTime? RetiredAtUtc { get; set; }
    public string? Notes { get; set; }

    public GeoPoint Location => new(Latitude, Longitude);

    /// <summary>Which report categories a kind of asset can be the cause of.</summary>
    public static IReadOnlySet<IssueCategory> CategoriesFor(AssetKind kind) => kind switch
    {
        AssetKind.PlayStructure => new HashSet<IssueCategory> { IssueCategory.BrokenPlayEquipment, IssueCategory.Vandalism, IssueCategory.Graffiti },
        AssetKind.LightPole => new HashSet<IssueCategory> { IssueCategory.Lighting, IssueCategory.Vandalism },
        AssetKind.Restroom => new HashSet<IssueCategory> { IssueCategory.Restroom, IssueCategory.Vandalism, IssueCategory.Graffiti },
        AssetKind.IrrigationController => new HashSet<IssueCategory> { IssueCategory.Irrigation },
        AssetKind.DrinkingFountain => new HashSet<IssueCategory> { IssueCategory.Irrigation, IssueCategory.Vandalism },
        AssetKind.Bench => new HashSet<IssueCategory> { IssueCategory.Vandalism, IssueCategory.Graffiti },
        AssetKind.TrailSegment => new HashSet<IssueCategory> { IssueCategory.TrailDamage, IssueCategory.FallenTree },
        _ => new HashSet<IssueCategory>(),
    };

    /// <summary>Every kind of asset a report of this category could be about.</summary>
    public static IReadOnlyList<AssetKind> KindsFor(IssueCategory category) =>
        Enum.GetValues<AssetKind>().Where(k => CategoriesFor(k).Contains(category)).ToList();

    /// <summary>
    /// The kind a category is specifically about (a lighting report is about a light pole), preferred
    /// over a nearer asset of another kind. Vandalism and graffiti have none: the nearest asset wins.
    /// </summary>
    public static AssetKind? PrimaryKindFor(IssueCategory category) => category switch
    {
        IssueCategory.Lighting => AssetKind.LightPole,
        IssueCategory.BrokenPlayEquipment => AssetKind.PlayStructure,
        IssueCategory.Restroom => AssetKind.Restroom,
        IssueCategory.Irrigation => AssetKind.IrrigationController,
        IssueCategory.TrailDamage or IssueCategory.FallenTree => AssetKind.TrailSegment,
        _ => null,
    };
}
