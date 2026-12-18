using System.Net.Http.Json;
using ParkOps.Api.Contracts;

namespace ParkOps.Api.Services;

/// <summary>Typed client for the Go dispatcher service (route optimization and hotspot clustering).</summary>
public sealed class DispatchClient(HttpClient http)
{
    public async Task<RoutePlan> OptimizeRouteAsync(RouteRequest request, CancellationToken ct)
    {
        using var resp = await http.PostAsJsonAsync("/v1/routes/optimize", request, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<RoutePlan>(ct)
               ?? throw new InvalidOperationException("Dispatcher returned an empty route plan.");
    }

    public async Task<HotspotResponse> FindHotspotsAsync(HotspotRequest request, CancellationToken ct)
    {
        using var resp = await http.PostAsJsonAsync("/v1/hotspots", request, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<HotspotResponse>(ct)
               ?? throw new InvalidOperationException("Dispatcher returned an empty hotspot response.");
    }

    public async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync("/readyz", ct);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}
