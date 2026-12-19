using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Contracts;

public sealed record SubmitRequestDto(
    IssueCategory Category,
    string Description,
    double Latitude,
    double Longitude,
    bool IsSafetyHazard = false,
    string? ReporterContact = null)
{
    public Dictionary<string, string[]> Validate()
    {
        var errors = new Dictionary<string, string[]>();
        if (!Enum.IsDefined(Category)) errors[nameof(Category)] = ["Unknown category."];
        if (string.IsNullOrWhiteSpace(Description) || Description.Trim().Length < 10)
            errors[nameof(Description)] = ["Describe the problem in at least 10 characters."];
        else if (Description.Length > 2000)
            errors[nameof(Description)] = ["Description must be 2000 characters or fewer."];
        if (!new GeoPoint(Latitude, Longitude).IsValid)
            errors[nameof(Latitude)] = ["Latitude/longitude are out of range."];
        if (ReporterContact is { Length: > 200 })
            errors[nameof(ReporterContact)] = ["Contact must be 200 characters or fewer."];
        return errors;
    }
}

public sealed record SubmitResultDto(
    string TrackingCode,
    RequestStatus Status,
    bool MergedWithExistingReport,
    string? ParkName,
    DateTime SlaDueAtUtc);

public sealed record TimelineEntryDto(string Type, RequestStatus? Status, DateTime AtUtc);

/// <summary>What a resident can see. Deliberately excludes contact info, notes and staff identities.</summary>
public sealed record PublicRequestDto(
    string TrackingCode,
    IssueCategory Category,
    RequestStatus Status,
    string? ParkName,
    int ReportCount,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? ResolvedAtUtc,
    IReadOnlyList<TimelineEntryDto> Timeline);

public sealed record StaffRequestDto(
    Guid Id,
    string TrackingCode,
    IssueCategory Category,
    string Description,
    double Latitude,
    double Longitude,
    bool IsSafetyHazard,
    RequestSource Source,
    int? ParkId,
    string? ParkName,
    RequestStatus Status,
    int PriorityScore,
    int ReportCount,
    Guid? DuplicateOfId,
    int? AssignedCrewId,
    string? AssignedCrewName,
    int? AssetId,
    string? AssetTag,
    string? AssetName,
    string? ReporterContact,
    string? ResolutionNotes,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime SlaDueAtUtc,
    bool SlaBreached,
    DateTime? ResolvedAtUtc,
    Guid ConcurrencyStamp,
    IReadOnlyList<RequestStatus> AllowedTransitions)
{
    public static StaffRequestDto From(ServiceRequest r) => new(
        r.Id, r.TrackingCode, r.Category, r.Description, r.Latitude, r.Longitude, r.IsSafetyHazard, r.Source,
        r.ParkId, r.Park?.Name, r.Status, r.PriorityScore, r.ReportCount, r.DuplicateOfId,
        r.AssignedCrewId, r.AssignedCrew?.Name, r.AssetId, r.Asset?.Tag, r.Asset?.Name, r.ReporterContact, r.ResolutionNotes,
        r.CreatedAtUtc, r.UpdatedAtUtc, r.SlaDueAtUtc, r.SlaBreached, r.ResolvedAtUtc,
        r.ConcurrencyStamp, StatusWorkflow.NextStates(r.Status));
}

public sealed record ChangeStatusDto(RequestStatus Status, string? Note, Guid? ConcurrencyStamp, Guid? DuplicateOfId = null);

public sealed record LinkAssetDto(int? AssetId, Guid? ConcurrencyStamp);

public sealed record AssignCrewDto(int CrewId, string? Note, Guid? ConcurrencyStamp);

public sealed record RequestEventDto(string Type, RequestStatus? FromStatus, RequestStatus? ToStatus, string Actor, string? Note, DateTime AtUtc);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public sealed record ParkDto(int Id, string Name, string District, double AreaAcres, double CenterLatitude, double CenterLongitude, int OpenRequests);

public sealed record CrewDto(int Id, string Name, IReadOnlyList<IssueCategory> Skills, double DepotLatitude, double DepotLongitude, int ShiftMinutes, int OpenAssignments);

public sealed record CrewSuggestionDto(
    int CrewId,
    string CrewName,
    double Score,
    double DistanceKm,
    int OpenAssignments,
    int CommittedMinutes,
    int ShiftMinutes,
    bool FitsToday,
    IReadOnlyList<string> Reasons);
