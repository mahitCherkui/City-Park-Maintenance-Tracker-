using System.Text.Json;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Contracts;

public sealed record ClaimRequestDto(int Max = 20);

public sealed record OutboxMessageDto(
    long Id, string Channel, string Recipient, string Template, JsonElement Payload, int Attempt)
{
    public static OutboxMessageDto From(Notification n) =>
        new(n.Id, n.Channel.ToString().ToLowerInvariant(), n.Recipient, n.Template,
            JsonDocument.Parse(n.PayloadJson).RootElement.Clone(), n.Attempts);
}

public sealed record DeliveryResultDto(bool Success, string? ProviderMessageId, string? Error, bool Permanent = false);

public sealed record NotificationFailureDto(
    long Id, string TrackingCode, string Channel, string RecipientMasked, string Template,
    int Attempts, string? LastError, DateTime CreatedAtUtc);

public sealed record NotificationHealthDto(
    IReadOnlyDictionary<string, int> ByStatus,
    int SentLast24Hours,
    double? MedianMinutesToSendLast24Hours,
    DateTime? OldestPendingAtUtc,
    IReadOnlyList<NotificationFailureDto> RecentFailures);
