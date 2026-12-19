using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

public sealed class NotificationOptions
{
    public const string Section = "Notifications";

    /// <summary>Shared secret the notifier sends as X-Internal-Token. Empty disables the internal API.</summary>
    public string InternalToken { get; set; } = "";
    public int LeaseSeconds { get; set; } = 120;
    public int MaxAttempts { get; set; } = 6;
    public int BaseBackoffSeconds { get; set; } = 30;
    public int MaxBatch { get; set; } = 50;

    public bool TokenMatches(string? presented) =>
        InternalToken.Length >= 16 && presented is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(InternalToken));
}

public sealed record DeliveryResult(bool Success, string? ProviderMessageId, string? Error, bool Permanent);

/// <summary>
/// Lease-based work queue over the outbox. Claimed rows are invisible to other workers until the
/// lease expires, so a notifier that crashes mid-send causes a retry, not a lost message
/// (at-least-once delivery; the notifier de-duplicates by notification id).
/// </summary>
public sealed class NotificationQueue(ParkOpsDbContext db, IOptions<NotificationOptions> options,
    [FromKeyedServices(Clocks.Domain)] TimeProvider clock)
{
    private readonly NotificationOptions _o = options.Value;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<List<Notification>> ClaimAsync(int max, CancellationToken ct)
    {
        max = Math.Clamp(max, 1, _o.MaxBatch);
        var now = Now;
        // SQLite has a single writer, so the read-then-update inside one transaction cannot race another claimer.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var batch = await db.Notifications
            .Where(n => (n.Status == NotificationStatus.Pending && n.NextAttemptAtUtc <= now)
                        || (n.Status == NotificationStatus.Sending && n.LeaseExpiresAtUtc < now))
            .OrderBy(n => n.NextAttemptAtUtc).ThenBy(n => n.Id)
            .Take(max)
            .ToListAsync(ct);
        foreach (var n in batch)
        {
            n.Status = NotificationStatus.Sending;
            n.Attempts++;
            n.LeaseExpiresAtUtc = now.AddSeconds(_o.LeaseSeconds);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch;
    }

    public async Task<Notification?> CompleteAsync(long id, DeliveryResult result, CancellationToken ct)
    {
        var n = await db.Notifications.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (n is null) return null;
        if (n.Status == NotificationStatus.Sent) return n; // duplicate ack: idempotent

        var now = Now;
        n.LeaseExpiresAtUtc = null;
        if (result.Success)
        {
            n.Status = NotificationStatus.Sent;
            n.SentAtUtc = now;
            n.ProviderMessageId = Truncate(result.ProviderMessageId, 200);
            n.LastError = null;
        }
        else
        {
            n.LastError = Truncate(result.Error ?? "unknown error", 1000);
            if (result.Permanent || n.Attempts >= _o.MaxAttempts)
            {
                n.Status = NotificationStatus.Failed;
            }
            else
            {
                n.Status = NotificationStatus.Pending;
                n.NextAttemptAtUtc = now.Add(Backoff(n.Attempts));
            }
        }
        await db.SaveChangesAsync(ct);
        return n;
    }

    /// <summary>Exponential backoff: base * 2^(attempt-1), capped at 1 hour.</summary>
    public TimeSpan Backoff(int attempts) =>
        TimeSpan.FromSeconds(Math.Min(3600, _o.BaseBackoffSeconds * Math.Pow(2, Math.Max(0, attempts - 1))));

    public async Task<Dictionary<string, int>> CountsAsync(CancellationToken ct) =>
        await db.Notifications.GroupBy(n => n.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key.ToString(), x => x.Count, ct);

    /// <summary>Delivery health for supervisors. Recipients are masked: staff never need full contact details here.</summary>
    public async Task<Contracts.NotificationHealthDto> HealthAsync(CancellationToken ct)
    {
        var now = Now;
        var since = now.AddHours(-24);
        var counts = await CountsAsync(ct);
        var sent = await db.Notifications.AsNoTracking()
            .Where(n => n.Status == NotificationStatus.Sent && n.SentAtUtc >= since)
            .Select(n => new { n.CreatedAtUtc, n.SentAtUtc })
            .ToListAsync(ct);
        var minutes = sent.Select(n => (n.SentAtUtc!.Value - n.CreatedAtUtc).TotalMinutes).Order().ToList();
        double? median = minutes.Count == 0 ? null : Math.Round(
            minutes.Count % 2 == 1 ? minutes[minutes.Count / 2] : (minutes[minutes.Count / 2 - 1] + minutes[minutes.Count / 2]) / 2, 1);
        var oldestPending = await db.Notifications.AsNoTracking()
            .Where(n => n.Status == NotificationStatus.Pending || n.Status == NotificationStatus.Sending)
            .OrderBy(n => n.CreatedAtUtc).Select(n => (DateTime?)n.CreatedAtUtc).FirstOrDefaultAsync(ct);
        var failures = await db.Notifications.AsNoTracking()
            .Where(n => n.Status == NotificationStatus.Failed)
            .OrderByDescending(n => n.Id).Take(20)
            .Join(db.ServiceRequests, n => n.ServiceRequestId, r => r.Id, (n, r) => new { n, r.TrackingCode })
            .ToListAsync(ct);
        return new Contracts.NotificationHealthDto(counts, sent.Count, median, oldestPending,
            failures.Select(f => new Contracts.NotificationFailureDto(f.n.Id, f.TrackingCode, f.n.Channel.ToString(),
                Mask(f.n.Recipient), f.n.Template, f.n.Attempts, f.n.LastError, f.n.CreatedAtUtc)).ToList());
    }

    public static string Mask(string recipient)
    {
        var at = recipient.IndexOf('@');
        if (at > 0) return recipient[0] + "***" + recipient[at..];
        return recipient.Length > 4 ? new string('*', recipient.Length - 4) + recipient[^4..] : "****";
    }

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
