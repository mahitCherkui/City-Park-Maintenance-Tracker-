using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using ParkOps.Api.Contracts;
using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Tests;

public class ApiIntegrationTests : IClassFixture<ParkOpsFactory>
{
    private readonly ParkOpsFactory _factory;
    private readonly HttpClient _public;

    public ApiIntegrationTests(ParkOpsFactory factory)
    {
        _factory = factory;
        _public = factory.CreateClient();
    }

    // Each test uses its own coordinates so duplicate detection does not couple tests.
    private async Task<SubmitResultDto> SubmitAsync(IssueCategory category, double lat, double lon, bool hazard = false, string desc = "Something is broken here")
    {
        var resp = await _public.PostAsJsonAsync("/api/requests", new SubmitRequestDto(category, desc, lat, lon, hazard, "resident@example.com"), TestJson.Options);
        Assert.True(resp.IsSuccessStatusCode, await resp.Content.ReadAsStringAsync());
        return (await resp.Content.ReadFromJsonAsync<SubmitResultDto>(TestJson.Options))!;
    }

    private async Task<StaffRequestDto> FindStaffAsync(HttpClient staff, string trackingCode)
    {
        var page = await staff.GetFromJsonAsync<PagedResult<StaffRequestDto>>("/api/staff/requests?openOnly=false&pageSize=200", TestJson.Options);
        return page!.Items.Single(i => i.TrackingCode == trackingCode);
    }

    [Fact]
    public async Task Submitting_inside_a_park_geofences_and_sets_sla()
    {
        var result = await SubmitAsync(IssueCategory.BrokenPlayEquipment, 40.0215, -105.2625, hazard: true);

        Assert.StartsWith("PK-", result.TrackingCode);
        Assert.False(result.MergedWithExistingReport);
        Assert.Equal("Oak Hollow Playground", result.ParkName);
        Assert.Equal(_factory.Clock.GetUtcNow().UtcDateTime.AddHours(4), result.SlaDueAtUtc);
    }

    [Fact]
    public async Task Nearby_report_of_same_issue_is_merged()
    {
        var first = await SubmitAsync(IssueCategory.Lighting, 40.0120, -105.2790);
        var second = await SubmitAsync(IssueCategory.Lighting, 40.01203, -105.27903); // ~4m away

        Assert.True(second.MergedWithExistingReport);
        Assert.Equal(first.TrackingCode, second.TrackingCode);

        var view = await _public.GetFromJsonAsync<PublicRequestDto>($"/api/requests/{first.TrackingCode}", TestJson.Options);
        Assert.Equal(2, view!.ReportCount);
    }

    [Fact]
    public async Task Simultaneous_reports_of_the_same_issue_all_succeed_and_merge()
    {
        var first = await SubmitAsync(IssueCategory.Vegetation, 40.0305, -105.2700);
        var tasks = Enumerable.Range(0, 12).Select(i => _public.PostAsJsonAsync("/api/requests",
            new SubmitRequestDto(IssueCategory.Vegetation, "Branches over the trail, storm damage", 40.0305 + i * 1e-6, -105.2700, false, null),
            TestJson.Options));
        var responses = await Task.WhenAll(tasks);

        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {r.Content.ReadAsStringAsync().Result}"));
        var view = await _public.GetFromJsonAsync<PublicRequestDto>($"/api/requests/{first.TrackingCode}", TestJson.Options);
        Assert.Equal(13, view!.ReportCount); // no report lost to a concurrency conflict
    }

    [Fact]
    public async Task Different_category_at_same_spot_is_not_merged()
    {
        var a = await SubmitAsync(IssueCategory.Graffiti, 40.0110, -105.2710);
        var b = await SubmitAsync(IssueCategory.Litter, 40.0110, -105.2710);
        Assert.NotEqual(a.TrackingCode, b.TrackingCode);
    }

    [Fact]
    public async Task Invalid_submission_returns_validation_problem()
    {
        var resp = await _public.PostAsJsonAsync("/api/requests", new SubmitRequestDto(IssueCategory.Litter, "short", 200, 0), TestJson.Options);
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("Description", body);
        Assert.Contains("Latitude", body);
    }

    [Fact]
    public async Task Public_view_hides_reporter_contact()
    {
        var r = await SubmitAsync(IssueCategory.Restroom, 40.0105, -105.2705);
        var json = await _public.GetStringAsync($"/api/requests/{r.TrackingCode}");
        Assert.DoesNotContain("resident@example.com", json);
    }

    [Fact]
    public async Task Staff_endpoints_require_auth()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _public.GetAsync("/api/staff/requests")).StatusCode);
    }

    [Fact]
    public async Task Wrong_password_is_rejected()
    {
        var resp = await _public.PostAsJsonAsync("/api/auth/token", new LoginDto("supervisor", "nope"));
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task Full_lifecycle_assign_work_resolve_close_with_audit_trail()
    {
        var staff = await _factory.StaffClientAsync();
        var submitted = await SubmitAsync(IssueCategory.Lighting, 40.0060, -105.2740);
        var req = await FindStaffAsync(staff, submitted.TrackingCode);
        Assert.Equal("Civic Commons", req.ParkName);

        var crews = await staff.GetFromJsonAsync<List<CrewDto>>("/api/staff/crews", TestJson.Options);
        var electrical = crews!.Single(c => c.Skills.Contains(IssueCategory.Lighting));

        var assigned = await PostAsync<StaffRequestDto>(staff, $"/api/staff/requests/{req.Id}/assign", new AssignCrewDto(electrical.Id, null, req.ConcurrencyStamp));
        Assert.Equal(RequestStatus.Assigned, assigned.Status);

        var working = await PostAsync<StaffRequestDto>(staff, $"/api/staff/requests/{req.Id}/status", new ChangeStatusDto(RequestStatus.InProgress, null, assigned.ConcurrencyStamp));
        var resolved = await PostAsync<StaffRequestDto>(staff, $"/api/staff/requests/{req.Id}/status", new ChangeStatusDto(RequestStatus.Resolved, "Replaced ballast and lamp", working.ConcurrencyStamp));
        Assert.NotNull(resolved.ResolvedAtUtc);
        await PostAsync<StaffRequestDto>(staff, $"/api/staff/requests/{req.Id}/status", new ChangeStatusDto(RequestStatus.Closed, null, resolved.ConcurrencyStamp));

        var history = await staff.GetFromJsonAsync<List<RequestEventDto>>($"/api/staff/requests/{req.Id}/history", TestJson.Options);
        Assert.Equal(
            [RequestEventTypes.Created, RequestEventTypes.Assigned, RequestEventTypes.StatusChanged, RequestEventTypes.StatusChanged, RequestEventTypes.StatusChanged],
            history!.Select(h => h.Type));
        Assert.All(history!.Skip(1), h => Assert.Equal("supervisor", h.Actor));

        var publicView = await _public.GetFromJsonAsync<PublicRequestDto>($"/api/requests/{submitted.TrackingCode}", TestJson.Options);
        Assert.Equal(RequestStatus.Closed, publicView!.Status);
    }

    [Fact]
    public async Task Illegal_transition_is_conflict()
    {
        var staff = await _factory.StaffClientAsync();
        var submitted = await SubmitAsync(IssueCategory.Vegetation, 40.0310, -105.2900);
        var req = await FindStaffAsync(staff, submitted.TrackingCode);

        var resp = await staff.PostAsJsonAsync($"/api/staff/requests/{req.Id}/status", new ChangeStatusDto(RequestStatus.Closed, null, null), TestJson.Options);
        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
    }

    [Fact]
    public async Task Stale_concurrency_stamp_is_conflict()
    {
        var staff = await _factory.StaffClientAsync();
        var submitted = await SubmitAsync(IssueCategory.Irrigation, 40.0305, -105.2600);
        var req = await FindStaffAsync(staff, submitted.TrackingCode);

        await PostAsync<StaffRequestDto>(staff, $"/api/staff/requests/{req.Id}/status", new ChangeStatusDto(RequestStatus.Triaged, null, req.ConcurrencyStamp));
        var resp = await staff.PostAsJsonAsync($"/api/staff/requests/{req.Id}/status", new ChangeStatusDto(RequestStatus.Rejected, null, req.ConcurrencyStamp), TestJson.Options);
        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
    }

    [Fact]
    public async Task Crew_member_cannot_reject_or_assign()
    {
        var tech = await _factory.StaffClientAsync("tech");
        var submitted = await SubmitAsync(IssueCategory.Vandalism, 40.0140, -105.2720);
        var req = await FindStaffAsync(tech, submitted.TrackingCode);

        var reject = await tech.PostAsJsonAsync($"/api/staff/requests/{req.Id}/status", new ChangeStatusDto(RequestStatus.Rejected, "spam", null), TestJson.Options);
        Assert.Equal(HttpStatusCode.Forbidden, reject.StatusCode);

        var assign = await tech.PostAsJsonAsync($"/api/staff/requests/{req.Id}/assign", new AssignCrewDto(1, null, null), TestJson.Options);
        Assert.Equal(HttpStatusCode.Forbidden, assign.StatusCode);
    }

    [Fact]
    public async Task Assigning_unqualified_crew_is_rejected()
    {
        var staff = await _factory.StaffClientAsync();
        var submitted = await SubmitAsync(IssueCategory.FallenTree, 40.0315, -105.2550);
        var req = await FindStaffAsync(staff, submitted.TrackingCode);
        var crews = await staff.GetFromJsonAsync<List<CrewDto>>("/api/staff/crews", TestJson.Options);
        var electrical = crews!.Single(c => c.Name.StartsWith("Facilities"));

        var resp = await staff.PostAsJsonAsync($"/api/staff/requests/{req.Id}/assign", new AssignCrewDto(electrical.Id, null, null), TestJson.Options);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, resp.StatusCode);
    }

    [Fact]
    public async Task Crew_route_falls_back_when_dispatcher_is_down()
    {
        var staff = await _factory.StaffClientAsync();
        var crews = await staff.GetFromJsonAsync<List<CrewDto>>("/api/staff/crews", TestJson.Options);
        var forestry = crews!.Single(c => c.Name.StartsWith("Forestry"));

        foreach (var (lat, lon) in new[] { (40.0302, -105.2950), (40.0318, -105.2850) })
        {
            var s = await SubmitAsync(IssueCategory.TrailDamage, lat, lon);
            var r = await FindStaffAsync(staff, s.TrackingCode);
            await PostAsync<StaffRequestDto>(staff, $"/api/staff/requests/{r.Id}/assign", new AssignCrewDto(forestry.Id, null, null));
        }

        var route = await staff.GetFromJsonAsync<CrewRouteDto>($"/api/staff/crews/{forestry.Id}/route", TestJson.Options);
        Assert.Equal("fallback", route!.Source);
        Assert.True(route.Stops.Count >= 2);
        Assert.Equal(Enumerable.Range(1, route.Stops.Count), route.Stops.Select(s => s.Sequence));
    }

    [Fact]
    public async Task Sla_monitor_flags_breaches()
    {
        var staff = await _factory.StaffClientAsync();
        var submitted = await SubmitAsync(IssueCategory.Litter, 40.0225, -105.2610, desc: "Overflowing bins by the entrance");

        _factory.Clock.Advance(TimeSpan.FromHours(73)); // litter SLA is 72h
        var monitor = _factory.Services.GetRequiredService<SlaMonitorService>();
        var (breached, _) = await monitor.ScanOnceAsync(CancellationToken.None);
        Assert.True(breached >= 1);

        var req = await FindStaffAsync(staff, submitted.TrackingCode);
        Assert.True(req.SlaBreached);

        var summary = await staff.GetFromJsonAsync<AnalyticsSummaryDto>("/api/staff/analytics/summary", TestJson.Options);
        Assert.True(summary!.BreachedOpen >= 1);
    }

    [Fact]
    public async Task Crew_suggestions_only_include_qualified_crews_ranked_by_score()
    {
        var staff = await _factory.StaffClientAsync();
        var submitted = await SubmitAsync(IssueCategory.Vegetation, 40.0306, -105.2780);
        var req = await FindStaffAsync(staff, submitted.TrackingCode);

        var suggestions = await staff.GetFromJsonAsync<List<CrewSuggestionDto>>($"/api/staff/requests/{req.Id}/crew-suggestions", TestJson.Options);

        // Vegetation: North Grounds and Forestry are equipped; Facilities is not.
        Assert.Equal(2, suggestions!.Count);
        Assert.DoesNotContain(suggestions, s => s.CrewName.StartsWith("Facilities"));
        Assert.Equal(suggestions.OrderByDescending(s => s.Score).Select(s => s.CrewId), suggestions.Select(s => s.CrewId));
        // The Forestry depot is ~0.2 km away at the greenway; it should win.
        Assert.StartsWith("Forestry", suggestions[0].CrewName);
        Assert.All(suggestions, s => Assert.NotEmpty(s.Reasons));
    }

    [Fact]
    public async Task Crew_suggestions_require_supervisor()
    {
        var tech = await _factory.StaffClientAsync("tech");
        var resp = await tech.GetAsync($"/api/staff/requests/{Guid.NewGuid()}/crew-suggestions");
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
    }

    [Fact]
    public async Task Health_endpoints_respond()
    {
        Assert.Equal(HttpStatusCode.OK, (await _public.GetAsync("/health/live")).StatusCode);
        var ready = await _public.GetAsync("/health/ready");
        // Dispatcher is down in tests, which only degrades readiness (still 200).
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Contains("Degraded", await ready.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Responses_carry_correlation_id()
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/parks");
        req.Headers.Add("X-Correlation-ID", "abc123");
        var resp = await _public.SendAsync(req);
        Assert.Equal("abc123", resp.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Theory]
    [InlineData("/ops/")]
    [InlineData("/ops/schedules")]
    [InlineData("/ops/notifications")]
    public async Task Supervisor_dashboard_and_its_routes_serve_the_blazor_shell(string path)
    {
        var html = await _public.GetStringAsync(path);
        Assert.Contains("<base href=\"/ops/\"", html);
        Assert.Contains("_framework/blazor.webassembly", html);
    }

    [Fact]
    public async Task Dashboard_fallback_does_not_swallow_api_or_asset_404s()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _public.GetAsync("/api/does-not-exist")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _public.GetAsync("/ops/missing.js")).StatusCode);
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        var resp = await client.PostAsJsonAsync(url, body, TestJson.Options);
        Assert.True(resp.IsSuccessStatusCode, $"{url}: {(int)resp.StatusCode} {await resp.Content.ReadAsStringAsync()}");
        return (await resp.Content.ReadFromJsonAsync<T>(TestJson.Options))!;
    }
}
