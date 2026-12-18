using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ParkOps.Api.Services;

namespace ParkOps.Api.Infrastructure;

public sealed class DispatcherHealthCheck(DispatchClient dispatcher) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        await dispatcher.IsHealthyAsync(ct)
            ? HealthCheckResult.Healthy("Dispatcher reachable")
            : new HealthCheckResult(context.Registration.FailureStatus, "Dispatcher unreachable; route planning uses local fallback");
}

public static class HealthResponseWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public static Task WriteAsync(HttpContext http, HealthReport report)
    {
        http.Response.ContentType = "application/json";
        var body = new
        {
            status = report.Status.ToString(),
            durationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 1),
            checks = report.Entries.ToDictionary(e => e.Key, e => new
            {
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
                durationMs = Math.Round(e.Value.Duration.TotalMilliseconds, 1)
            })
        };
        return http.Response.WriteAsync(JsonSerializer.Serialize(body, Json));
    }
}
