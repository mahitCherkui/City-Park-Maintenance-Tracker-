using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

public sealed class SlaOptions
{
    public const string Section = "Sla";

    /// <summary>Target resolution time, in hours, per category. Missing categories use <see cref="DefaultHours"/>.</summary>
    public Dictionary<IssueCategory, int> Hours { get; set; } = new()
    {
        [IssueCategory.FallenTree] = 24,
        [IssueCategory.BrokenPlayEquipment] = 48,
        [IssueCategory.Lighting] = 72,
        [IssueCategory.Restroom] = 48,
        [IssueCategory.TrailDamage] = 120,
        [IssueCategory.Irrigation] = 96,
        [IssueCategory.Vandalism] = 72,
        [IssueCategory.Graffiti] = 120,
        [IssueCategory.Vegetation] = 240,
        [IssueCategory.Litter] = 72,
    };

    public int DefaultHours { get; set; } = 168;

    /// <summary>Safety hazards are always due within this many hours, regardless of category.</summary>
    public int SafetyHazardHours { get; set; } = 4;

    /// <summary>How often the background monitor scans for breaches.</summary>
    public TimeSpan ScanInterval { get; set; } = TimeSpan.FromMinutes(5);
}

public sealed class DuplicateDetectionOptions
{
    public const string Section = "DuplicateDetection";
    public double RadiusMeters { get; set; } = 75;
    public int LookbackDays { get; set; } = 14;
}

public sealed class DispatcherOptions
{
    public const string Section = "Dispatcher";
    public string BaseUrl { get; set; } = "http://localhost:8081";
    public double AverageSpeedKmh { get; set; } = 25;
    public int DefaultServiceMinutes { get; set; } = 30;
}

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "parkops";
    public string Audience { get; set; } = "parkops-staff";
    public string SigningKey { get; set; } = "";
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(10);
}
