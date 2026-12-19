using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

/// <summary>Rough on-site time by job type, used for route scheduling and crew capacity.</summary>
public static class JobEstimates
{
    public static int Minutes(IssueCategory c, int defaultMinutes = 30) => c switch
    {
        IssueCategory.FallenTree => 120,
        IssueCategory.BrokenPlayEquipment => 90,
        IssueCategory.TrailDamage => 90,
        IssueCategory.Irrigation => 60,
        IssueCategory.Lighting => 45,
        IssueCategory.Restroom => 45,
        IssueCategory.Graffiti => 40,
        IssueCategory.Litter => 15,
        _ => defaultMinutes
    };
}
