using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

/// <summary>Decides which request changes residents hear about and enqueues them.</summary>
public static partial class NotificationOutbox
{
    private static readonly Dictionary<RequestStatus, string> StatusTemplates = new()
    {
        [RequestStatus.Assigned] = "assigned",
        [RequestStatus.InProgress] = "in_progress",
        [RequestStatus.Resolved] = "resolved",
        [RequestStatus.Rejected] = "rejected",
    };

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"^\+?[0-9(][0-9\s\-().]{6,18}[0-9]$")]
    private static partial Regex PhoneRegex();

    /// <summary>Classifies free-form contact text. Phone numbers are normalised to E.164 (+1 default).</summary>
    public static (NotificationChannel Channel, string Recipient)? ParseContact(string? contact)
    {
        if (string.IsNullOrWhiteSpace(contact)) return null;
        var c = contact.Trim();
        if (EmailRegex().IsMatch(c)) return (NotificationChannel.Email, c.ToLowerInvariant());
        if (PhoneRegex().IsMatch(c))
        {
            var digits = new string(c.Where(char.IsDigit).ToArray());
            if (c.StartsWith('+')) return (NotificationChannel.Sms, "+" + digits);
            if (digits.Length == 10) return (NotificationChannel.Sms, "+1" + digits);
            if (digits.Length == 11 && digits[0] == '1') return (NotificationChannel.Sms, "+" + digits);
        }
        return null;
    }

    /// <summary>Adds the contact as a subscriber (once) and sends them a receipt with the tracking code.</summary>
    public static void Subscribe(ParkOpsDbContext db, ServiceRequest r, string? contact, string? parkName, bool merged, DateTime now)
    {
        if (ParseContact(contact) is not { } target) return;
        var already = db.RequestSubscribers.Local.Any(s => s.ServiceRequestId == r.Id && s.Recipient == target.Recipient)
                      || db.RequestSubscribers.Any(s => s.ServiceRequestId == r.Id && s.Recipient == target.Recipient);
        if (already) return;

        db.RequestSubscribers.Add(new RequestSubscriber
        {
            ServiceRequestId = r.Id, Channel = target.Channel, Recipient = target.Recipient, CreatedAtUtc = now
        });
        Add(db, r, merged ? "received_merged" : "received", parkName, target, now);
    }

    /// <summary>Notifies every subscriber of a resident-visible status change.</summary>
    public static async Task EnqueueStatusChangeAsync(ParkOpsDbContext db, ServiceRequest r, RequestStatus to, DateTime now, CancellationToken ct)
    {
        if (!StatusTemplates.TryGetValue(to, out var template)) return;
        var subscribers = await db.RequestSubscribers.Where(s => s.ServiceRequestId == r.Id)
            .Select(s => new { s.Channel, s.Recipient }).ToListAsync(ct);
        foreach (var s in subscribers) Add(db, r, template, r.Park?.Name, (s.Channel, s.Recipient), now);
    }

    private static void Add(ParkOpsDbContext db, ServiceRequest r, string template, string? parkName,
        (NotificationChannel Channel, string Recipient) target, DateTime now)
    {
        db.Notifications.Add(new Notification
        {
            ServiceRequestId = r.Id,
            Channel = target.Channel,
            Recipient = target.Recipient,
            Template = template,
            // Only what the message needs: no staff names, no internal notes except the resolution summary.
            PayloadJson = JsonSerializer.Serialize(new
            {
                trackingCode = r.TrackingCode,
                category = r.Category.ToString(),
                parkName,
                status = r.Status.ToString(),
                slaDueAtUtc = r.SlaDueAtUtc,
                reportCount = r.ReportCount,
                resolution = template == "resolved" ? r.ResolutionNotes : null,
            }),
            CreatedAtUtc = now,
            NextAttemptAtUtc = now,
        });
    }
}
