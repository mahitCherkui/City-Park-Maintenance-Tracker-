namespace ParkOps.Api.Contracts;

public sealed record CategoryStatsDto(
    string Category,
    int Open,
    int ResolvedLast30Days,
    double? MedianHoursToResolve,
    double? SlaCompliancePercent);

public sealed record ParkStatsDto(int ParkId, string ParkName, int Open, int SafetyHazardsOpen, int Breached);

public sealed record AnalyticsSummaryDto(
    DateTime GeneratedAtUtc,
    int OpenTotal,
    int OpenSafetyHazards,
    int BreachedOpen,
    double? SlaCompliancePercentLast30Days,
    double? MedianHoursToResolveLast30Days,
    IReadOnlyList<CategoryStatsDto> ByCategory,
    IReadOnlyList<ParkStatsDto> ByPark);
