using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

public sealed class PreventiveMaintenanceOptions
{
    public const string Section = "PreventiveMaintenance";
    public bool Enabled { get; set; } = true;
    public TimeSpan ScanInterval { get; set; } = TimeSpan.FromHours(1);
}

public sealed record GenerationResult(int Created, int Skipped);

/// <summary>Creates work orders for preventive maintenance schedules as they come due.</summary>
public sealed class PreventiveMaintenanceService(
    ParkOpsDbContext db,
    [FromKeyedServices(Clocks.Domain)] TimeProvider clock,
    ILogger<PreventiveMaintenanceService> logger)
{
    public async Task<GenerationResult> GenerateDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var schedules = await db.MaintenanceSchedules
            .Include(s => s.Park)
            .Where(s => s.Active)
            .ToListAsync(ct);

        int created = 0, skipped = 0;
        foreach (var s in schedules.Where(s => s.NextDueUtc.AddDays(-s.LeadDays) <= now))
        {
            // Don't stack up copies of the same job: if last cycle's work order is still open,
            // skip this occurrence and surface it, instead of flooding the queue.
            var previousOpen = s.LastRequestId is { } lastId && await db.ServiceRequests
                .AnyAsync(r => r.Id == lastId && ServiceRequest.OpenStatuses.Contains(r.Status), ct);

            if (previousOpen)
            {
                s.SkippedCount++;
                skipped++;
                logger.LogWarning("Preventive schedule {Id} ({Title}) skipped: previous work order still open", s.Id, s.Title);
            }
            else
            {
                var location = s.Latitude is { } lat && s.Longitude is { } lon
                    ? new GeoPoint(lat, lon)
                    : s.Park!.Centroid;
                var request = new ServiceRequest
                {
                    TrackingCode = TrackingCode.New(),
                    Source = RequestSource.Preventive,
                    MaintenanceScheduleId = s.Id,
                    Category = s.Category,
                    Description = $"[Preventive] {s.Title}" + (string.IsNullOrWhiteSpace(s.Instructions) ? "" : $": {s.Instructions}"),
                    Latitude = location.Latitude,
                    Longitude = location.Longitude,
                    ParkId = s.ParkId,
                    CreatedAtUtc = now,
                    // Preventive work is due on its scheduled date, not a reactive SLA window.
                    SlaDueAtUtc = s.NextDueUtc > now ? s.NextDueUtc : now.AddDays(1),
                };
                request.PriorityScore = PriorityCalculator.Score(request, now);
                request.Events.Add(new RequestEvent
                {
                    Type = RequestEventTypes.Created,
                    ToStatus = RequestStatus.Submitted,
                    Actor = "system",
                    Note = $"Generated from preventive schedule #{s.Id}",
                    AtUtc = now
                });
                db.ServiceRequests.Add(request);
                s.LastRequestId = request.Id;
                s.LastGeneratedAtUtc = now;
                created++;
            }

            // Advance past now, skipping any occurrences missed while the service was down.
            do { s.NextDueUtc = s.NextDueUtc.AddDays(s.IntervalDays); }
            while (s.NextDueUtc.AddDays(-s.LeadDays) <= now);
        }

        if (created > 0 || skipped > 0)
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Preventive maintenance: {Created} work order(s) created, {Skipped} skipped", created, skipped);
        }
        return new GenerationResult(created, skipped);
    }
}

public sealed class PreventiveMaintenanceWorker(
    IServiceScopeFactory scopes,
    IOptions<PreventiveMaintenanceOptions> options,
    ILogger<PreventiveMaintenanceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.ScanInterval);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<PreventiveMaintenanceService>().GenerateDueAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Preventive maintenance scan failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
