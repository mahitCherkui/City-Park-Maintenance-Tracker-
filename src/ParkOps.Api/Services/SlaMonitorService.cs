using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

/// <summary>
/// Periodically flags open requests that have blown their SLA and re-scores priorities
/// so ageing work rises in the staff queue.
/// </summary>
public sealed class SlaMonitorService(
    IServiceScopeFactory scopes,
    IOptions<SlaOptions> options,
    [FromKeyedServices(Clocks.Domain)] TimeProvider clock,
    ILogger<SlaMonitorService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.ScanInterval, clock);
        do
        {
            try
            {
                var (breached, rescored) = await ScanOnceAsync(stoppingToken);
                if (breached > 0 || rescored > 0)
                    logger.LogInformation("SLA scan: {Breached} newly breached, {Rescored} re-prioritised", breached, rescored);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "SLA scan failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<(int Breached, int Rescored)> ScanOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ParkOpsDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;

        var open = await db.ServiceRequests
            .Where(r => ServiceRequest.OpenStatuses.Contains(r.Status) && r.DuplicateOfId == null)
            .ToListAsync(ct);

        int breached = 0, rescored = 0;
        foreach (var r in open)
        {
            if (!r.SlaBreached && now > r.SlaDueAtUtc)
            {
                r.SlaBreached = true;
                breached++;
                db.RequestEvents.Add(new RequestEvent
                {
                    ServiceRequestId = r.Id,
                    Type = RequestEventTypes.SlaBreached,
                    Note = $"SLA due {r.SlaDueAtUtc:u} has passed",
                    AtUtc = now
                });
            }

            var score = PriorityCalculator.Score(r, now);
            if (score != r.PriorityScore)
            {
                r.PriorityScore = score;
                rescored++;
            }
        }

        if (breached > 0 || rescored > 0) await db.SaveChangesAsync(ct);
        return (breached, rescored);
    }
}
