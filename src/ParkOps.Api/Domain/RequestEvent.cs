namespace ParkOps.Api.Domain;

/// <summary>Append-only audit trail entry for a <see cref="ServiceRequest"/>.</summary>
public class RequestEvent
{
    public long Id { get; set; }
    public Guid ServiceRequestId { get; set; }
    public string Type { get; set; } = "";
    public RequestStatus? FromStatus { get; set; }
    public RequestStatus? ToStatus { get; set; }
    public string Actor { get; set; } = "system";
    public string? Note { get; set; }
    public DateTime AtUtc { get; set; }
}

public static class RequestEventTypes
{
    public const string Created = "created";
    public const string DuplicateReport = "duplicate_report";
    public const string StatusChanged = "status_changed";
    public const string Assigned = "assigned";
    public const string SlaBreached = "sla_breached";
    public const string PriorityRecalculated = "priority_recalculated";
    public const string AssetLinked = "asset_linked";
}
