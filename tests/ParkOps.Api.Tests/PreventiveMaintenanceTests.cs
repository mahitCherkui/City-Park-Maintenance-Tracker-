using System.Net;
using System.Net.Http.Json;
using ParkOps.Api.Contracts;
using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Tests;

/// <summary>Uses its own factory so clock changes don't affect other test classes.</summary>
public class PreventiveMaintenanceTests : IClassFixture<ParkOpsFactory>
{
    private readonly ParkOpsFactory _factory;
    public PreventiveMaintenanceTests(ParkOpsFactory factory) => _factory = factory;

    private DateTime Now => _factory.Clock.GetUtcNow().UtcDateTime;

    private async Task<List<StaffRequestDto>> PreventiveWorkAsync(HttpClient staff, string title)
    {
        var page = await staff.GetFromJsonAsync<PagedResult<StaffRequestDto>>("/api/staff/requests?openOnly=false&pageSize=200", TestJson.Options);
        return page!.Items.Where(r => r.Source == RequestSource.Preventive && r.Description.Contains(title)).ToList();
    }

    private static async Task<GenerationResult> GenerateAsync(HttpClient staff)
    {
        var resp = await staff.PostAsync("/api/staff/schedules/generate", null);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<GenerationResult>(TestJson.Options))!;
    }

    [Fact]
    public async Task Schedule_lifecycle_generates_skips_and_catches_up()
    {
        var staff = await _factory.StaffClientAsync();
        var parks = await staff.GetFromJsonAsync<List<ParkDto>>("/api/parks", TestJson.Options);
        var oak = parks!.Single(p => p.Name == "Oak Hollow Playground");
        const string title = "Swing hardware check";

        var created = await staff.PostAsJsonAsync("/api/staff/schedules",
            new CreateScheduleDto(oak.Id, IssueCategory.BrokenPlayEquipment, title, "Inspect S-hooks", 7, Now.AddDays(1), LeadDays: 2), TestJson.Options);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var schedule = (await created.Content.ReadFromJsonAsync<ScheduleDto>(TestJson.Options))!;

        // Due tomorrow with a 2-day lead: generated now, placed in the park, due on the schedule date.
        await GenerateAsync(staff);
        var work = Assert.Single(await PreventiveWorkAsync(staff, title));
        Assert.Equal(oak.Id, work.ParkId);
        Assert.Equal(schedule.NextDueUtc, work.SlaDueAtUtc);

        // Next cycle while last week's job is still open: skipped, not duplicated.
        _factory.Clock.Advance(TimeSpan.FromDays(7));
        await GenerateAsync(staff);
        Assert.Single(await PreventiveWorkAsync(staff, title));
        var schedules = await staff.GetFromJsonAsync<List<ScheduleDto>>("/api/staff/schedules", TestJson.Options);
        Assert.Equal(1, schedules!.Single(s => s.Id == schedule.Id).SkippedCount);

        // Close it out, then after a long outage only one new job is created and the date jumps ahead.
        await staff.PostAsJsonAsync($"/api/staff/requests/{work.Id}/status", new ChangeStatusDto(RequestStatus.Rejected, "test", null), TestJson.Options);
        _factory.Clock.Advance(TimeSpan.FromDays(30));
        await GenerateAsync(staff);
        Assert.Equal(2, (await PreventiveWorkAsync(staff, title)).Count);

        var after = (await staff.GetFromJsonAsync<List<ScheduleDto>>("/api/staff/schedules", TestJson.Options))!.Single(s => s.Id == schedule.Id);
        Assert.True(after.NextDueUtc.AddDays(-after.LeadDays) > Now);
    }

    [Fact]
    public async Task Paused_schedules_do_not_generate()
    {
        var staff = await _factory.StaffClientAsync();
        var parks = await staff.GetFromJsonAsync<List<ParkDto>>("/api/parks", TestJson.Options);
        const string title = "Paused fountain check";

        var resp = await staff.PostAsJsonAsync("/api/staff/schedules",
            new CreateScheduleDto(parks![0].Id, IssueCategory.Irrigation, title, null, 14, Now, LeadDays: 1), TestJson.Options);
        var s = (await resp.Content.ReadFromJsonAsync<ScheduleDto>(TestJson.Options))!;
        await staff.PostAsJsonAsync($"/api/staff/schedules/{s.Id}/active", new SetActiveDto(false), TestJson.Options);

        await GenerateAsync(staff);
        Assert.Empty(await PreventiveWorkAsync(staff, title));
    }

    [Theory]
    [InlineData(0, 0)]       // interval too short
    [InlineData(7, 7)]       // lead >= interval
    public async Task Invalid_schedules_are_rejected(int interval, int lead)
    {
        var staff = await _factory.StaffClientAsync();
        var resp = await staff.PostAsJsonAsync("/api/staff/schedules",
            new CreateScheduleDto(1, IssueCategory.Litter, "Bad", null, interval, Now, lead), TestJson.Options);
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Crew_members_cannot_manage_schedules()
    {
        var tech = await _factory.StaffClientAsync("tech");
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/staff/schedules")).StatusCode);
    }
}
