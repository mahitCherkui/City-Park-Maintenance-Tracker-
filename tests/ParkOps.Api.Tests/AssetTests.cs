using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using ParkOps.Api.Contracts;
using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Tests;

public class AssetRulesTests
{
    [Fact]
    public void Every_category_with_a_primary_kind_is_served_by_that_kind()
    {
        foreach (var c in Enum.GetValues<IssueCategory>())
            if (Asset.PrimaryKindFor(c) is { } k)
                Assert.Contains(c, Asset.CategoriesFor(k));
    }

    [Fact]
    public void Reliability_counts_failures_mean_interval_and_flags_replacement()
    {
        var svc = new AssetReliabilityService(null!, Options.Create(new AssetOptions()), TimeProvider.System);
        var now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var rel = svc.Compute([(now.AddDays(-100), false), (now.AddDays(-40), false), (now.AddDays(-10), true)], now);
        Assert.Equal(3, rel.FailuresLast365Days);
        Assert.Equal(3, rel.FailuresInReplacementWindow);
        Assert.Equal(1, rel.OpenNow);
        Assert.Equal(45, rel.MeanDaysBetweenFailures);
        Assert.Equal(now.AddDays(-10), rel.LastFailureAtUtc);
        Assert.True(rel.ReplacementCandidate);

        var quiet = svc.Compute([(now.AddDays(-300), false), (now.AddDays(-20), false)], now);
        Assert.False(quiet.ReplacementCandidate); // only one failure inside the 180-day window
        Assert.Null(svc.Compute([], now).MeanDaysBetweenFailures);
    }
}

/// <summary>Own factory so asset failure counts are predictable.</summary>
public class AssetTests(ParkOpsFactory factory) : IClassFixture<ParkOpsFactory>
{
    private async Task<SubmitResultDto> SubmitAsync(IssueCategory cat, double lat, double lon)
    {
        var resp = await factory.CreateClient().PostAsJsonAsync("/api/requests",
            new SubmitRequestDto(cat, "Problem reported for asset test", lat, lon, false, null), TestJson.Options);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<SubmitResultDto>(TestJson.Options))!;
    }

    private static async Task<StaffRequestDto> FindAsync(HttpClient staff, string code)
    {
        var page = await staff.GetFromJsonAsync<PagedResult<StaffRequestDto>>("/api/staff/requests?openOnly=false&pageSize=200", TestJson.Options);
        return page!.Items.Single(r => r.TrackingCode == code);
    }

    private static async Task<List<AssetDto>> AssetsAsync(HttpClient staff, string query = "") =>
        (await staff.GetFromJsonAsync<List<AssetDto>>("/api/staff/assets" + query, TestJson.Options))!;

    [Fact]
    public async Task Reports_link_to_the_nearest_matching_asset_and_repeat_failures_flag_replacement()
    {
        var staff = await factory.StaffClientAsync();

        // 10 m from the plaza light CC-L01; a restroom (wrong kind for lighting) is closer to nothing relevant.
        var first = await SubmitAsync(IssueCategory.Lighting, 40.00609, -105.27400);
        var req = await FindAsync(staff, first.TrackingCode);
        Assert.Equal("CC-L01", req.AssetTag);

        // Far from any light: no link.
        var nowhere = await SubmitAsync(IssueCategory.Lighting, 40.0300, -105.2600);
        Assert.Null((await FindAsync(staff, nowhere.TrackingCode)).AssetId);

        // Two more lighting failures at the same light on later days (spaced out so they don't merge as duplicates).
        for (var i = 0; i < 2; i++)
        {
            factory.Clock.Advance(TimeSpan.FromDays(20));
            await SubmitAsync(IssueCategory.Lighting, 40.00605, -105.27405);
        }

        var flagged = await AssetsAsync(staff, "?replacementOnly=true");
        var light = Assert.Single(flagged, a => a.Tag == "CC-L01");
        Assert.True(light.Reliability.FailuresInReplacementWindow >= 3);
        Assert.NotNull(light.Reliability.MeanDaysBetweenFailures);

        var detail = await staff.GetFromJsonAsync<AssetDetailDto>($"/api/staff/assets/{light.Id}", TestJson.Options);
        Assert.True(detail!.History.Count >= 3);
        Assert.Contains(detail.History, h => h.TrackingCode == first.TrackingCode);
    }

    [Fact]
    public async Task Staff_can_relink_but_not_to_an_incompatible_or_retired_asset()
    {
        var supervisor = await factory.StaffClientAsync();
        var assets = await AssetsAsync(supervisor);
        var swings = assets.Single(a => a.Tag == "OH-P02");
        var fountain = assets.Single(a => a.Tag == "RP-DF1");

        var r = await FindAsync(supervisor, (await SubmitAsync(IssueCategory.BrokenPlayEquipment, 40.0222, -105.2622)).TrackingCode);

        var wrongKind = await supervisor.PostAsJsonAsync($"/api/staff/requests/{r.Id}/asset", new LinkAssetDto(fountain.Id, r.ConcurrencyStamp), TestJson.Options);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongKind.StatusCode);

        var ok = await supervisor.PostAsJsonAsync($"/api/staff/requests/{r.Id}/asset", new LinkAssetDto(swings.Id, r.ConcurrencyStamp), TestJson.Options);
        ok.EnsureSuccessStatusCode();
        var linked = (await ok.Content.ReadFromJsonAsync<StaffRequestDto>(TestJson.Options))!;
        Assert.Equal("OH-P02", linked.AssetTag);

        var history = await supervisor.GetFromJsonAsync<List<RequestEventDto>>($"/api/staff/requests/{r.Id}/history", TestJson.Options);
        Assert.Contains(history!, h => h.Type == RequestEventTypes.AssetLinked && h.Note!.Contains("OH-P02"));

        // A new asset, retired, cannot be linked; retired assets drop out of the default list.
        var created = await supervisor.PostAsJsonAsync("/api/staff/assets",
            new CreateAssetDto(swings.ParkId, AssetKind.PlayStructure, "oh-p09", "Spinner", 40.0219, -105.2620), TestJson.Options);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var spinner = (await created.Content.ReadFromJsonAsync<AssetDto>(TestJson.Options))!;
        Assert.Equal("OH-P09", spinner.Tag);
        Assert.Equal(HttpStatusCode.Conflict, (await supervisor.PostAsJsonAsync("/api/staff/assets",
            new CreateAssetDto(swings.ParkId, AssetKind.Bench, "OH-P09", "Dup", 40.0219, -105.2620), TestJson.Options)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await supervisor.PostAsync($"/api/staff/assets/{spinner.Id}/retire", null)).StatusCode);
        var retired = await supervisor.PostAsJsonAsync($"/api/staff/requests/{r.Id}/asset", new LinkAssetDto(spinner.Id, linked.ConcurrencyStamp), TestJson.Options);
        Assert.Equal(HttpStatusCode.Conflict, retired.StatusCode);
        Assert.DoesNotContain(await AssetsAsync(supervisor), a => a.Tag == "OH-P09");
    }

    [Fact]
    public async Task Crew_members_can_view_but_not_manage_assets()
    {
        var tech = await factory.StaffClientAsync("tech");
        Assert.NotEmpty(await AssetsAsync(tech));
        var create = await tech.PostAsJsonAsync("/api/staff/assets",
            new CreateAssetDto(1, AssetKind.Bench, "X-1", "Bench", 40.01, -105.27), TestJson.Options);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
    }
}
