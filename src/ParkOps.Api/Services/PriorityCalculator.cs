using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

/// <summary>
/// Scores a request 0-100 so crews work the most impactful items first.
/// Severity of the category is the baseline; safety hazards, corroborating reports,
/// age, and SLA breaches push the score up.
/// </summary>
public static class PriorityCalculator
{
    private static readonly Dictionary<IssueCategory, int> Severity = new()
    {
        [IssueCategory.FallenTree] = 60,
        [IssueCategory.BrokenPlayEquipment] = 55,
        [IssueCategory.Lighting] = 40,
        [IssueCategory.TrailDamage] = 35,
        [IssueCategory.Restroom] = 30,
        [IssueCategory.Vandalism] = 30,
        [IssueCategory.Irrigation] = 25,
        [IssueCategory.Graffiti] = 20,
        [IssueCategory.Litter] = 15,
        [IssueCategory.Vegetation] = 15,
        [IssueCategory.Other] = 15,
    };

    public static int BaseSeverity(IssueCategory c) => Severity.GetValueOrDefault(c, 15);

    public static int Score(ServiceRequest r, DateTime nowUtc)
    {
        double score = BaseSeverity(r.Category);

        if (r.IsSafetyHazard) score += 25;

        // Diminishing returns for corroborating reports: 2 reports +6, 4 +12, 8 +18, capped.
        if (r.ReportCount > 1) score += Math.Min(20, 6 * Math.Log2(r.ReportCount));

        // Older items creep up so nothing starves: +1 per day open, capped.
        var ageDays = Math.Max(0, (nowUtc - r.CreatedAtUtc).TotalDays);
        score += Math.Min(10, ageDays);

        if (r.SlaBreached) score += 15;
        else
        {
            // Within the last 20% of the SLA window, start ramping up.
            var window = (r.SlaDueAtUtc - r.CreatedAtUtc).TotalMinutes;
            var remaining = (r.SlaDueAtUtc - nowUtc).TotalMinutes;
            if (window > 0 && remaining < window * 0.2) score += 8;
        }

        return (int)Math.Clamp(Math.Round(score), 0, 100);
    }
}
