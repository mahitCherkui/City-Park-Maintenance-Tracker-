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

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
