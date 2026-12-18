using Microsoft.Extensions.Options;
using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Tests;

public class PriorityCalculatorTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private static ServiceRequest Req(IssueCategory c, bool hazard = false, int reports = 1, double ageHours = 0, double slaHours = 72, bool breached = false) => new()
    {
        Category = c,
        IsSafetyHazard = hazard,
        ReportCount = reports,
        CreatedAtUtc = Now.AddHours(-ageHours),
        SlaDueAtUtc = Now.AddHours(-ageHours + slaHours),
        SlaBreached = breached
    };

    [Fact]
    public void Fallen_tree_outranks_litter() =>
        Assert.True(PriorityCalculator.Score(Req(IssueCategory.FallenTree), Now) > PriorityCalculator.Score(Req(IssueCategory.Litter), Now));

    [Fact]
    public void Safety_hazard_raises_priority() =>
        Assert.Equal(25, PriorityCalculator.Score(Req(IssueCategory.Graffiti, hazard: true), Now) - PriorityCalculator.Score(Req(IssueCategory.Graffiti), Now));

    [Fact]
    public void Corroborating_reports_have_diminishing_returns()
    {
        var one = PriorityCalculator.Score(Req(IssueCategory.Lighting), Now);
        var two = PriorityCalculator.Score(Req(IssueCategory.Lighting, reports: 2), Now);
        var four = PriorityCalculator.Score(Req(IssueCategory.Lighting, reports: 4), Now);
        var hundred = PriorityCalculator.Score(Req(IssueCategory.Lighting, reports: 100), Now);
        Assert.True(two > one);
        Assert.True(four - two <= two - one);
        Assert.True(hundred - one <= 20);
    }

    [Fact]
    public void Breached_items_get_a_boost() =>
        Assert.True(PriorityCalculator.Score(Req(IssueCategory.Litter, ageHours: 80, breached: true), Now)
                    > PriorityCalculator.Score(Req(IssueCategory.Litter, ageHours: 10), Now));

    [Fact]
    public void Score_is_clamped_to_100() =>
        Assert.Equal(100, PriorityCalculator.Score(Req(IssueCategory.FallenTree, hazard: true, reports: 64, ageHours: 400, breached: true), Now));
}

public class SlaPolicyTests
{
    private readonly SlaPolicy _policy = new(Options.Create(new SlaOptions()));

    [Fact]
    public void Uses_category_target() =>
        Assert.Equal(TimeSpan.FromHours(24), _policy.TargetFor(IssueCategory.FallenTree, false));

    [Fact]
    public void Safety_hazard_caps_target() =>
        Assert.Equal(TimeSpan.FromHours(4), _policy.TargetFor(IssueCategory.Vegetation, true));

    [Fact]
    public void Unknown_category_uses_default() =>
        Assert.Equal(TimeSpan.FromHours(168), _policy.TargetFor(IssueCategory.Other, false));
}

public class StatusWorkflowTests
{
    [Theory]
    [InlineData(RequestStatus.Submitted, RequestStatus.Triaged, true)]
    [InlineData(RequestStatus.Assigned, RequestStatus.InProgress, true)]
    [InlineData(RequestStatus.InProgress, RequestStatus.Resolved, true)]
    [InlineData(RequestStatus.Resolved, RequestStatus.Closed, true)]
    [InlineData(RequestStatus.Submitted, RequestStatus.Closed, false)]
    [InlineData(RequestStatus.Closed, RequestStatus.InProgress, false)]
    [InlineData(RequestStatus.Duplicate, RequestStatus.Triaged, false)]
    public void Transitions(RequestStatus from, RequestStatus to, bool allowed) =>
        Assert.Equal(allowed, StatusWorkflow.CanTransition(from, to));

    [Fact]
    public void Rejecting_and_reopening_require_supervisor()
    {
        Assert.True(StatusWorkflow.RequiresSupervisor(RequestStatus.Submitted, RequestStatus.Rejected));
        Assert.True(StatusWorkflow.RequiresSupervisor(RequestStatus.Resolved, RequestStatus.InProgress));
        Assert.False(StatusWorkflow.RequiresSupervisor(RequestStatus.Assigned, RequestStatus.InProgress));
    }

    [Fact]
    public void Every_status_has_a_transition_entry()
    {
        foreach (var s in Enum.GetValues<RequestStatus>())
            Assert.NotNull(StatusWorkflow.NextStates(s));
    }
}

public class TrackingCodeTests
{
    [Fact]
    public void Codes_are_well_formed_and_unique()
    {
        var codes = Enumerable.Range(0, 5000).Select(_ => TrackingCode.New()).ToList();
        Assert.All(codes, c => Assert.Matches("^PK-[0-9A-HJKMNP-TV-Z]{8}$", c));
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }
}

public class FallbackPlannerTests
{
    [Fact]
    public void Respects_shift_and_priority()
    {
        var start = new DateTime(2026, 6, 1, 7, 0, 0, DateTimeKind.Utc);
        var req = new Contracts.RouteRequest(
            new(40.01, -105.27), start, 120, 25, true,
            [
                new("low", 40.011, -105.271, 10, 60, null),
                new("high", 40.012, -105.272, 90, 60, null),
                new("mid", 40.013, -105.273, 50, 60, null),
            ]);

        var plan = FallbackPlanner.Plan(req);

        Assert.Equal("high", plan.Stops[0].Id);
        Assert.Contains(plan.Dropped, d => d.Id == "low");
        Assert.All(plan.Stops, s => Assert.True(s.DepartAt <= start.AddMinutes(120)));
    }
}

public class MedianTests
{
    [Fact]
    public void Median_handles_even_odd_and_empty()
    {
        Assert.Null(AnalyticsService.Median([]));
        Assert.Equal(2, AnalyticsService.Median([3, 1, 2]));
        Assert.Equal(2.5, AnalyticsService.Median([4, 1, 2, 3]));
    }
}
