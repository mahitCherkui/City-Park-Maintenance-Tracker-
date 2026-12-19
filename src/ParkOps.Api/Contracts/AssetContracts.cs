using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Contracts;

public sealed record AssetDto(
    int Id, string Tag, string Name, AssetKind Kind, int ParkId, string? ParkName,
    double Latitude, double Longitude, DateOnly? InstalledOn, bool Active, string? Notes,
    AssetReliability Reliability)
{
    public static AssetDto From(Asset a, AssetReliability rel) => new(
        a.Id, a.Tag, a.Name, a.Kind, a.ParkId, a.Park?.Name, a.Latitude, a.Longitude, a.InstalledOn, a.Active, a.Notes, rel);
}

public sealed record AssetFailureDto(Guid RequestId, string TrackingCode, IssueCategory Category, RequestStatus Status,
    DateTime CreatedAtUtc, DateTime? ResolvedAtUtc, string? ResolutionNotes);

public sealed record AssetDetailDto(AssetDto Asset, IReadOnlyList<AssetFailureDto> History);

public sealed record CreateAssetDto(int ParkId, AssetKind Kind, string Tag, string Name, double Latitude, double Longitude,
    DateOnly? InstalledOn = null, string? Notes = null)
{
    public Dictionary<string, string[]> Validate()
    {
        var e = new Dictionary<string, string[]>();
        if (!Enum.IsDefined(Kind)) e[nameof(Kind)] = ["Unknown asset kind."];
        if (string.IsNullOrWhiteSpace(Tag) || Tag.Trim().Length > 24) e[nameof(Tag)] = ["Tag is required (max 24 characters)."];
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 120) e[nameof(Name)] = ["Name is required (max 120 characters)."];
        if (!new GeoPoint(Latitude, Longitude).IsValid) e[nameof(Latitude)] = ["Location is out of range."];
        if (Notes is { Length: > 1000 }) e[nameof(Notes)] = ["Notes must be 1000 characters or fewer."];
        return e;
    }
}
