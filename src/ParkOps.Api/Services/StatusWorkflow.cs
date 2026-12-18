using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

/// <summary>Allowed lifecycle transitions for a service request.</summary>
public static class StatusWorkflow
{
    private static readonly Dictionary<RequestStatus, RequestStatus[]> Allowed = new()
    {
        [RequestStatus.Submitted] = [RequestStatus.Triaged, RequestStatus.Assigned, RequestStatus.Rejected, RequestStatus.Duplicate],
        [RequestStatus.Triaged] = [RequestStatus.Assigned, RequestStatus.Rejected, RequestStatus.Duplicate],
        [RequestStatus.Assigned] = [RequestStatus.InProgress, RequestStatus.Triaged, RequestStatus.Resolved],
        [RequestStatus.InProgress] = [RequestStatus.Resolved, RequestStatus.Assigned],
        [RequestStatus.Resolved] = [RequestStatus.Closed, RequestStatus.InProgress],
        [RequestStatus.Closed] = [],
        [RequestStatus.Rejected] = [RequestStatus.Triaged],
        [RequestStatus.Duplicate] = [],
    };

    public static bool CanTransition(RequestStatus from, RequestStatus to) =>
        Allowed.TryGetValue(from, out var next) && next.Contains(to);

    public static IReadOnlyList<RequestStatus> NextStates(RequestStatus from) =>
        Allowed.TryGetValue(from, out var next) ? next : [];

    /// <summary>Transitions only a supervisor may make (re-opening and rejecting).</summary>
    public static bool RequiresSupervisor(RequestStatus from, RequestStatus to) =>
        to == RequestStatus.Rejected ||
        (from == RequestStatus.Rejected && to == RequestStatus.Triaged) ||
        (from == RequestStatus.Resolved && to == RequestStatus.InProgress);
}
