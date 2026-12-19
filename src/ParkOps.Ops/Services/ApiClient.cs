using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ParkOps.Ops.Services;

public sealed class ApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>Typed client for the staff API. Signs the user out when the token is rejected.</summary>
public sealed class ApiClient(HttpClient http, Session session, JsonSerializerOptions json)
{
    public Task<TokenResponse> LoginAsync(string username, string password) =>
        SendAsync<TokenResponse>(HttpMethod.Post, "/api/auth/token", new { username, password }, auth: false);

    public Task<AnalyticsSummary> SummaryAsync() => SendAsync<AnalyticsSummary>(HttpMethod.Get, "/api/staff/analytics/summary");
    public Task<List<Park>> ParksAsync() => SendAsync<List<Park>>(HttpMethod.Get, "/api/parks", auth: false);
    public Task<List<Schedule>> SchedulesAsync() => SendAsync<List<Schedule>>(HttpMethod.Get, "/api/staff/schedules");
    public Task<Schedule> CreateScheduleAsync(CreateSchedule s) => SendAsync<Schedule>(HttpMethod.Post, "/api/staff/schedules", s);
    public Task<Schedule> SetScheduleActiveAsync(int id, bool active) =>
        SendAsync<Schedule>(HttpMethod.Post, $"/api/staff/schedules/{id}/active", new { active });
    public Task<GenerationResult> GenerateDueAsync() => SendAsync<GenerationResult>(HttpMethod.Post, "/api/staff/schedules/generate");
    public Task<List<AssetItem>> AssetsAsync(bool replacementOnly = false) =>
        SendAsync<List<AssetItem>>(HttpMethod.Get, "/api/staff/assets" + (replacementOnly ? "?replacementOnly=true" : ""));
    public Task<AssetDetail> AssetAsync(int id) => SendAsync<AssetDetail>(HttpMethod.Get, $"/api/staff/assets/{id}");
    public Task<NotificationHealth> NotificationHealthAsync() => SendAsync<NotificationHealth>(HttpMethod.Get, "/api/staff/notifications/health");

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body = null, bool auth = true)
    {
        using var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body, options: json);
        if (auth && session.Token is { } token) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await http.SendAsync(req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized && auth)
        {
            await session.SignOutAsync();
            throw new ApiException(resp.StatusCode, "Your session expired. Please sign in again.");
        }
        if (!resp.IsSuccessStatusCode) throw new ApiException(resp.StatusCode, await ProblemMessageAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<T>(json))!;
    }

    private static async Task<string> ProblemMessageAsync(HttpResponseMessage resp)
    {
        if (resp.StatusCode == HttpStatusCode.Forbidden) return "This page is for supervisors.";
        if (resp.StatusCode == HttpStatusCode.TooManyRequests) return "Too many attempts. Wait a minute and try again.";
        try
        {
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (root.TryGetProperty("errors", out var errors))
                return string.Join(" ", errors.EnumerateObject().SelectMany(e => e.Value.EnumerateArray().Select(v => v.GetString())));
            if (root.TryGetProperty("detail", out var detail) && detail.GetString() is { Length: > 0 } d) return d;
            if (root.TryGetProperty("title", out var title)) return title.GetString() ?? resp.ReasonPhrase ?? "Request failed";
        }
        catch (JsonException) { }
        return $"{(int)resp.StatusCode} {resp.ReasonPhrase}";
    }
}
