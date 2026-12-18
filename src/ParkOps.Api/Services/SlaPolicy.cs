using Microsoft.Extensions.Options;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

public sealed class SlaPolicy(IOptions<SlaOptions> options)
{
    private readonly SlaOptions _o = options.Value;

    public TimeSpan TargetFor(IssueCategory category, bool isSafetyHazard)
    {
        var hours = _o.Hours.TryGetValue(category, out var h) ? h : _o.DefaultHours;
        if (isSafetyHazard) hours = Math.Min(hours, _o.SafetyHazardHours);
        return TimeSpan.FromHours(hours);
    }

    public DateTime DueAt(IssueCategory category, bool isSafetyHazard, DateTime createdUtc) =>
        createdUtc + TargetFor(category, isSafetyHazard);
}
