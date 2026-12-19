using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ParkOps.Api.Contracts;
using ParkOps.Api.Domain;
using ParkOps.Api.Endpoints;
using ParkOps.Api.Services;

namespace ParkOps.Api.Tests;

public class ContactParsingTests
{
    [Theory]
    [InlineData("Resident@Example.com", NotificationChannel.Email, "resident@example.com")]
    [InlineData("(303) 555-0142", NotificationChannel.Sms, "+13035550142")]
    [InlineData("1-303-555-0142", NotificationChannel.Sms, "+13035550142")]
    [InlineData("+44 20 7946 0958", NotificationChannel.Sms, "+442079460958")]
    public void Recognises_email_and_phone(string input, NotificationChannel channel, string recipient)
    {
        var parsed = NotificationOutbox.ParseContact(input);
        Assert.Equal((channel, recipient), parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("call me maybe")]
    [InlineData("555-0142")] // too short to be a dialable number
    public void Ignores_unusable_contact(string? input) => Assert.Null(NotificationOutbox.ParseContact(input));
}

/// <summary>Own factory (and database) so outbox contents are predictable.</summary>
public class NotificationTests : IClassFixture<ParkOpsFactory>
{
    private readonly ParkOpsFactory _factory;
    private readonly HttpClient _notifier;

    public NotificationTests(ParkOpsFactory factory)
    {
        _factory = factory;
        _notifier = factory.CreateClient();
        _notifier.DefaultRequestHeaders.Add(InternalEndpoints.TokenHeader, ParkOpsFactory.InternalToken);
    }

    private async Task<List<OutboxMessageDto>> ClaimAsync(int max = 50)
    {
        var resp = await _notifier.PostAsJsonAsync("/internal/notifications/claim", new ClaimRequestDto(max));
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<List<OutboxMessageDto>>(TestJson.Options))!;
    }

    private async Task AckAsync(long id, bool success, bool permanent = false)
    {
        var resp = await _notifier.PostAsJsonAsync($"/internal/notifications/{id}/result",
            new DeliveryResultDto(success, success ? $"msg-{id}" : null, success ? null : "provider 503", permanent));
        resp.EnsureSuccessStatusCode();
    }

    private async Task DrainAsync()
    {
        foreach (var m in await ClaimAsync()) await AckAsync(m.Id, true);
    }

    private async Task<SubmitResultDto> SubmitAsync(string? contact, double lat = 40.0125, double lon = -105.2750, IssueCategory cat = IssueCategory.Lighting)
    {
        var resp = await _factory.CreateClient().PostAsJsonAsync("/api/requests",
            new SubmitRequestDto(cat, "Lamp post is dark at night", lat, lon, false, contact), TestJson.Options);
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<SubmitResultDto>(TestJson.Options))!;
    }

    private static string Code(OutboxMessageDto m) => m.Payload.GetProperty("trackingCode").GetString()!;

    [Fact]
    public async Task Internal_api_rejects_missing_or_wrong_token()
    {
        var anon = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/internal/notifications/claim", new ClaimRequestDto())).StatusCode);
        anon.DefaultRequestHeaders.Add(InternalEndpoints.TokenHeader, "wrong-token-wrong-token");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/internal/notifications/claim", new ClaimRequestDto())).StatusCode);
    }

    [Fact]
    public async Task Merged_reporters_all_hear_when_the_shared_issue_is_resolved()
    {
        await DrainAsync();
        var first = await SubmitAsync("first@example.com", 40.0300, -105.2600, IssueCategory.Litter);
        var second = await SubmitAsync("(303) 555-0199", 40.03001, -105.26001, IssueCategory.Litter);
        await SubmitAsync("first@example.com", 40.03002, -105.26002, IssueCategory.Litter); // same person again: no second subscription
        await SubmitAsync(null, 40.03003, -105.26003, IssueCategory.Litter);                 // anonymous: nothing to send
        Assert.True(second.MergedWithExistingReport);

        var receipts = (await ClaimAsync()).Where(m => Code(m) == first.TrackingCode).ToList();
        Assert.Equal(["received", "received_merged"], receipts.Select(m => m.Template));
        Assert.Equal(["email", "sms"], receipts.Select(m => m.Channel));
        Assert.Equal("+13035550199", receipts[1].Recipient);
        foreach (var m in receipts) await AckAsync(m.Id, true);

        var staff = await _factory.StaffClientAsync();
        var page = await staff.GetFromJsonAsync<PagedResult<StaffRequestDto>>("/api/staff/requests?pageSize=200", TestJson.Options);
        var req = page!.Items.Single(r => r.TrackingCode == first.TrackingCode);
        var crews = await staff.GetFromJsonAsync<List<CrewDto>>("/api/staff/crews", TestJson.Options);
        var grounds = crews!.First(c => c.Skills.Contains(IssueCategory.Litter));
        var assignResp = await staff.PostAsJsonAsync($"/api/staff/requests/{req.Id}/assign",
            new AssignCrewDto(grounds.Id, null, req.ConcurrencyStamp), TestJson.Options);
        assignResp.EnsureSuccessStatusCode();
        var assigned = (await assignResp.Content.ReadFromJsonAsync<StaffRequestDto>(TestJson.Options))!;

        var assignedUpdates = await ClaimAsync();
        Assert.Equal(2, assignedUpdates.Count);
        Assert.All(assignedUpdates, m => Assert.Equal("assigned", m.Template));
        Assert.DoesNotContain(grounds.Name, JsonSerializer.Serialize(assignedUpdates)); // no internal crew names
        foreach (var m in assignedUpdates) await AckAsync(m.Id, true);

        var resolved = await staff.PostAsJsonAsync($"/api/staff/requests/{req.Id}/status",
            new ChangeStatusDto(RequestStatus.Resolved, "Litter picked and bin emptied", assigned.ConcurrencyStamp), TestJson.Options);
        resolved.EnsureSuccessStatusCode();

        var updates = await ClaimAsync();
        Assert.Equal(2, updates.Count);
        Assert.All(updates, m =>
        {
            Assert.Equal("resolved", m.Template);
            Assert.Equal("Litter picked and bin emptied", m.Payload.GetProperty("resolution").GetString());
        });
        Assert.DoesNotContain("supervisor", JsonSerializer.Serialize(updates));
        foreach (var m in updates) await AckAsync(m.Id, true);
    }

    [Fact]
    public async Task Failed_delivery_backs_off_then_gives_up_after_max_attempts()
    {
        await DrainAsync();
        var r = await SubmitAsync("retry@example.com", 40.0126, -105.2751, IssueCategory.Graffiti);
        var m = Assert.Single(await ClaimAsync(), x => Code(x) == r.TrackingCode);
        Assert.Equal(1, m.Attempt);

        await AckAsync(m.Id, success: false);
        Assert.Empty(await ClaimAsync()); // backing off (30 s)

        for (var attempt = 2; attempt <= 6; attempt++)
        {
            _factory.Clock.Advance(TimeSpan.FromHours(1));
            var retry = Assert.Single(await ClaimAsync());
            Assert.Equal(attempt, retry.Attempt);
            await AckAsync(retry.Id, success: false);
        }
        _factory.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Empty(await ClaimAsync()); // failed permanently after 6 attempts

        var stats = await _notifier.GetFromJsonAsync<Dictionary<string, int>>("/internal/notifications/stats");
        Assert.Equal(1, stats!["Failed"]);

        var supervisor = await _factory.StaffClientAsync();
        var health = await supervisor.GetFromJsonAsync<NotificationHealthDto>("/api/staff/notifications/health", TestJson.Options);
        var failure = Assert.Single(health!.RecentFailures);
        Assert.Equal(r.TrackingCode, failure.TrackingCode);
        Assert.Equal("r***@example.com", failure.RecipientMasked);
        Assert.Equal(6, failure.Attempts);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await (await _factory.StaffClientAsync("tech")).GetAsync("/api/staff/notifications/health")).StatusCode);
    }

    [Fact]
    public async Task Expired_lease_is_reclaimed_and_duplicate_acks_are_idempotent()
    {
        await DrainAsync();
        var r = await SubmitAsync("lease@example.com", 40.0127, -105.2752, IssueCategory.Vandalism);
        var m = Assert.Single(await ClaimAsync(), x => Code(x) == r.TrackingCode);
        Assert.Empty(await ClaimAsync()); // leased to the first worker

        _factory.Clock.Advance(TimeSpan.FromMinutes(3)); // worker crashed; lease (120 s) expired
        var again = Assert.Single(await ClaimAsync());
        Assert.Equal(m.Id, again.Id);
        Assert.Equal(2, again.Attempt);

        await AckAsync(m.Id, true);
        await AckAsync(m.Id, true);
        Assert.Empty(await ClaimAsync());
    }
}
