namespace ParkOps.Api.Domain;

/// <summary>
/// A resident-reported problem in a park. Duplicate reports of the same problem are folded
/// into a single "primary" request, which raises its <see cref="ReportCount"/> and priority.
/// </summary>
public class ServiceRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TrackingCode { get; set; } = "";

    public IssueCategory Category { get; set; }
    public string Description { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public bool IsSafetyHazard { get; set; }

    /// <summary>Optional e-mail or phone for status updates. Never exposed on public endpoints.</summary>
    public string? ReporterContact { get; set; }

    public int? ParkId { get; set; }
    public Park? Park { get; set; }

    public int? AssetId { get; set; }
    public Asset? Asset { get; set; }

    public RequestSource Source { get; set; } = RequestSource.Resident;
    public int? MaintenanceScheduleId { get; set; }

    public RequestStatus Status { get; set; } = RequestStatus.Submitted;
    public int PriorityScore { get; set; }
    public int ReportCount { get; set; } = 1;

    public Guid? DuplicateOfId { get; set; }
    public ServiceRequest? DuplicateOf { get; set; }

    public int? AssignedCrewId { get; set; }
    public Crew? AssignedCrew { get; set; }

    public string? ResolutionNotes { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime SlaDueAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    public bool SlaBreached { get; set; }

    /// <summary>Optimistic concurrency token, rotated on every save.</summary>
    public Guid ConcurrencyStamp { get; set; } = Guid.NewGuid();

    public List<RequestEvent> Events { get; set; } = [];

    public GeoPoint Location => new(Latitude, Longitude);

    public bool IsOpen => Status is RequestStatus.Submitted or RequestStatus.Triaged
        or RequestStatus.Assigned or RequestStatus.InProgress;

    public static readonly RequestStatus[] OpenStatuses =
        [RequestStatus.Submitted, RequestStatus.Triaged, RequestStatus.Assigned, RequestStatus.InProgress];
}
