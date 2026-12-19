namespace ParkOps.Api.Domain;

/// <summary>
/// Recurring preventive work (e.g. monthly playground safety inspection). The preventive
/// maintenance worker turns each due occurrence into a regular <see cref="ServiceRequest"/>
/// so it flows through the same queue, routing, SLA tracking and reporting as resident reports.
/// </summary>
public class MaintenanceSchedule
{
    public int Id { get; set; }
    public int ParkId { get; set; }
    public Park? Park { get; set; }
    public IssueCategory Category { get; set; }
    public string Title { get; set; } = "";
    public string Instructions { get; set; } = "";
    public int IntervalDays { get; set; }

    /// <summary>Date the next occurrence is due; the work order is created <see cref="LeadDays"/> before.</summary>
    public DateTime NextDueUtc { get; set; }
    public int LeadDays { get; set; } = 2;

    /// <summary>Optional exact spot; defaults to the park centroid.</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    public bool Active { get; set; } = true;
    public Guid? LastRequestId { get; set; }
    public DateTime? LastGeneratedAtUtc { get; set; }
    public int SkippedCount { get; set; }
}
