using ParkOps.Api.Domain;

namespace ParkOps.Api.Contracts;

public sealed record ScheduleDto(
    int Id, int ParkId, string? ParkName, IssueCategory Category, string Title, string Instructions,
    int IntervalDays, int LeadDays, DateTime NextDueUtc, bool Active,
    DateTime? LastGeneratedAtUtc, Guid? LastRequestId, int SkippedCount)
{
    public static ScheduleDto From(MaintenanceSchedule s) => new(
        s.Id, s.ParkId, s.Park?.Name, s.Category, s.Title, s.Instructions, s.IntervalDays, s.LeadDays,
        s.NextDueUtc, s.Active, s.LastGeneratedAtUtc, s.LastRequestId, s.SkippedCount);
}

public sealed record CreateScheduleDto(
    int ParkId, IssueCategory Category, string Title, string? Instructions,
    int IntervalDays, DateTime FirstDueUtc, int LeadDays = 2, double? Latitude = null, double? Longitude = null)
{
    public Dictionary<string, string[]> Validate()
    {
        var e = new Dictionary<string, string[]>();
        if (!Enum.IsDefined(Category)) e[nameof(Category)] = ["Unknown category."];
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 120) e[nameof(Title)] = ["Title is required (max 120 characters)."];
        if (Instructions is { Length: > 2000 }) e[nameof(Instructions)] = ["Instructions must be 2000 characters or fewer."];
        if (IntervalDays is < 1 or > 730) e[nameof(IntervalDays)] = ["Interval must be 1-730 days."];
        if (LeadDays < 0 || LeadDays >= IntervalDays) e[nameof(LeadDays)] = ["Lead days must be at least 0 and shorter than the interval."];
        if ((Latitude is null) != (Longitude is null) ||
            (Latitude is { } lat && Longitude is { } lon && !new GeoPoint(lat, lon).IsValid))
            e[nameof(Latitude)] = ["Provide both latitude and longitude, within range, or neither."];
        return e;
    }
}

public sealed record SetActiveDto(bool Active);
