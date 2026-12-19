namespace ParkOps.Ops.Services;

// Client-side view of the API's JSON contracts (camelCase, enums as strings).

public sealed record TokenResponse(string AccessToken, DateTime ExpiresAtUtc, string Role, string DisplayName);

public sealed record CategoryStats(string Category, int Open, int ResolvedLast30Days, double? MedianHoursToResolve, double? SlaCompliancePercent);

public sealed record ParkStats(int ParkId, string ParkName, int Open, int SafetyHazardsOpen, int Breached);

public sealed record AnalyticsSummary(
    DateTime GeneratedAtUtc, int OpenTotal, int OpenSafetyHazards, int BreachedOpen,
    double? SlaCompliancePercentLast30Days, double? MedianHoursToResolveLast30Days,
    List<CategoryStats> ByCategory, List<ParkStats> ByPark);

public sealed record Park(int Id, string Name, string District);

public sealed record Schedule(
    int Id, int ParkId, string? ParkName, string Category, string Title, string Instructions,
    int IntervalDays, int LeadDays, DateTime NextDueUtc, bool Active,
    DateTime? LastGeneratedAtUtc, Guid? LastRequestId, int SkippedCount);

public sealed record CreateSchedule(int ParkId, string Category, string Title, string? Instructions, int IntervalDays, DateTime FirstDueUtc, int LeadDays);

public sealed record GenerationResult(int Created, int Skipped);

public sealed record NotificationFailure(long Id, string TrackingCode, string Channel, string RecipientMasked, string Template, int Attempts, string? LastError, DateTime CreatedAtUtc);

public sealed record NotificationHealth(
    Dictionary<string, int> ByStatus, int SentLast24Hours, double? MedianMinutesToSendLast24Hours,
    DateTime? OldestPendingAtUtc, List<NotificationFailure> RecentFailures);

public static class Categories
{
    public static readonly string[] All =
        ["Litter", "Graffiti", "BrokenPlayEquipment", "Lighting", "Vegetation", "Irrigation", "Restroom", "TrailDamage", "FallenTree", "Vandalism", "Other"];

    /// <summary>"BrokenPlayEquipment" → "Broken play equipment".</summary>
    public static string Humanize(string value)
    {
        var chars = new List<char>(value.Length + 4);
        for (var i = 0; i < value.Length; i++)
        {
            if (i > 0 && char.IsUpper(value[i])) { chars.Add(' '); chars.Add(char.ToLowerInvariant(value[i])); }
            else chars.Add(value[i]);
        }
        return new string([.. chars]);
    }
}

public sealed record AssetReliability(int FailuresLast365Days, int FailuresInReplacementWindow, int OpenNow,
    DateTime? LastFailureAtUtc, double? MeanDaysBetweenFailures, bool ReplacementCandidate);

public sealed record AssetItem(int Id, string Tag, string Name, string Kind, int ParkId, string? ParkName,
    double Latitude, double Longitude, DateOnly? InstalledOn, bool Active, string? Notes, AssetReliability Reliability);

public sealed record AssetFailure(Guid RequestId, string TrackingCode, string Category, string Status,
    DateTime CreatedAtUtc, DateTime? ResolvedAtUtc, string? ResolutionNotes);

public sealed record AssetDetail(AssetItem Asset, List<AssetFailure> History);
