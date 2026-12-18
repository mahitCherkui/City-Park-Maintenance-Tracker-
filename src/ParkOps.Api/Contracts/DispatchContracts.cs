using System.Text.Json.Serialization;

namespace ParkOps.Api.Contracts;

// Wire format shared with the Go dispatcher service (snake_case JSON).

public sealed record LatLon(
    [property: JsonPropertyName("lat")] double Lat,
    [property: JsonPropertyName("lon")] double Lon);

public sealed record RouteStopInput(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("lat")] double Lat,
    [property: JsonPropertyName("lon")] double Lon,
    [property: JsonPropertyName("priority")] int Priority,
    [property: JsonPropertyName("service_minutes")] int ServiceMinutes,
    [property: JsonPropertyName("due_at")] DateTime? DueAt);

public sealed record RouteRequest(
    [property: JsonPropertyName("depot")] LatLon Depot,
    [property: JsonPropertyName("start_at")] DateTime StartAt,
    [property: JsonPropertyName("shift_minutes")] int ShiftMinutes,
    [property: JsonPropertyName("speed_kmh")] double SpeedKmh,
    [property: JsonPropertyName("return_to_depot")] bool ReturnToDepot,
    [property: JsonPropertyName("stops")] IReadOnlyList<RouteStopInput> Stops);

public sealed record PlannedStop(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("sequence")] int Sequence,
    [property: JsonPropertyName("arrive_at")] DateTime ArriveAt,
    [property: JsonPropertyName("depart_at")] DateTime DepartAt,
    [property: JsonPropertyName("leg_km")] double LegKm,
    [property: JsonPropertyName("late")] bool Late);

public sealed record DroppedStop(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("reason")] string Reason);

public sealed record RoutePlan(
    [property: JsonPropertyName("stops")] IReadOnlyList<PlannedStop> Stops,
    [property: JsonPropertyName("dropped")] IReadOnlyList<DroppedStop> Dropped,
    [property: JsonPropertyName("total_km")] double TotalKm,
    [property: JsonPropertyName("total_minutes")] double TotalMinutes,
    [property: JsonPropertyName("late_count")] int LateCount,
    [property: JsonPropertyName("algorithm")] string Algorithm);

public sealed record HotspotPoint(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("lat")] double Lat,
    [property: JsonPropertyName("lon")] double Lon,
    [property: JsonPropertyName("weight")] double Weight);

public sealed record HotspotRequest(
    [property: JsonPropertyName("eps_meters")] double EpsMeters,
    [property: JsonPropertyName("min_points")] int MinPoints,
    [property: JsonPropertyName("points")] IReadOnlyList<HotspotPoint> Points);

public sealed record Hotspot(
    [property: JsonPropertyName("cluster_id")] int ClusterId,
    [property: JsonPropertyName("center")] LatLon Center,
    [property: JsonPropertyName("radius_meters")] double RadiusMeters,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("total_weight")] double TotalWeight,
    [property: JsonPropertyName("member_ids")] IReadOnlyList<string> MemberIds);

public sealed record HotspotResponse(
    [property: JsonPropertyName("hotspots")] IReadOnlyList<Hotspot> Hotspots,
    [property: JsonPropertyName("noise_count")] int NoiseCount);

/// <summary>A crew's day plan enriched with request details for the field tablet.</summary>
public sealed record CrewRouteDto(
    int CrewId,
    string CrewName,
    string Source,
    double TotalKm,
    double TotalMinutes,
    int LateCount,
    IReadOnlyList<CrewRouteStopDto> Stops,
    IReadOnlyList<CrewRouteDroppedDto> Deferred);

public sealed record CrewRouteStopDto(
    int Sequence,
    string TrackingCode,
    string Category,
    string? ParkName,
    double Latitude,
    double Longitude,
    int PriorityScore,
    DateTime ArriveAtUtc,
    DateTime DepartAtUtc,
    DateTime SlaDueAtUtc,
    bool WillMissSla);

public sealed record CrewRouteDroppedDto(string TrackingCode, string Reason);
