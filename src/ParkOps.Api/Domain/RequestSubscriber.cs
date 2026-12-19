namespace ParkOps.Api.Domain;

/// <summary>
/// A resident who asked for updates on a request. Duplicate reports are merged into one request,
/// so every reporter is kept as a subscriber and hears when the shared problem is fixed.
/// </summary>
public class RequestSubscriber
{
    public long Id { get; set; }
    public Guid ServiceRequestId { get; set; }
    public NotificationChannel Channel { get; set; }
    public string Recipient { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}
