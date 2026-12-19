namespace ParkOps.Api.Domain;

public enum NotificationChannel { Email, Sms }

public enum NotificationStatus { Pending, Sending, Sent, Failed }

/// <summary>
/// Transactional outbox row: written in the same SaveChanges as the status change it announces,
/// so a notification is never lost or sent for a change that rolled back. The Go notifier
/// service claims, delivers and acknowledges rows through the internal API.
/// </summary>
public class Notification
{
    public long Id { get; set; }
    public Guid ServiceRequestId { get; set; }
    public NotificationChannel Channel { get; set; }
    public string Recipient { get; set; } = "";

    /// <summary>Template key understood by the notifier, e.g. "received", "resolved".</summary>
    public string Template { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";

    public NotificationStatus Status { get; set; } = NotificationStatus.Pending;
    public int Attempts { get; set; }
    public DateTime NextAttemptAtUtc { get; set; }
    public DateTime? LeaseExpiresAtUtc { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }
    public string? ProviderMessageId { get; set; }
    public string? LastError { get; set; }
}
