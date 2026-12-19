using Microsoft.EntityFrameworkCore;
using ParkOps.Api.Contracts;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Endpoints;

/// <summary>Supervisor management of recurring preventive maintenance.</summary>
public static class ScheduleEndpoints
{
    public static RouteGroupBuilder MapScheduleEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/staff/schedules").WithTags("Preventive maintenance")
            .RequireAuthorization(StaffEndpoints.SupervisorPolicy);

        g.MapGet("/", async (ParkOpsDbContext db, CancellationToken ct) =>
                (await db.MaintenanceSchedules.AsNoTracking().Include(s => s.Park)
                    .OrderBy(s => s.NextDueUtc).ToListAsync(ct))
                .Select(ScheduleDto.From).ToList())
            .WithName("ListSchedules");

        g.MapPost("/", async (CreateScheduleDto dto, ParkOpsDbContext db, CancellationToken ct) =>
            {
                var errors = dto.Validate();
                if (errors.Count > 0) return Results.ValidationProblem(errors);
                var park = await db.Parks.FirstOrDefaultAsync(p => p.Id == dto.ParkId, ct);
                if (park is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["ParkId"] = ["Unknown park."] });

                var s = new MaintenanceSchedule
                {
                    ParkId = park.Id, Park = park, Category = dto.Category, Title = dto.Title.Trim(),
                    Instructions = dto.Instructions?.Trim() ?? "", IntervalDays = dto.IntervalDays,
                    LeadDays = dto.LeadDays, NextDueUtc = dto.FirstDueUtc.ToUniversalTime(),
                    Latitude = dto.Latitude, Longitude = dto.Longitude,
                };
                db.MaintenanceSchedules.Add(s);
                await db.SaveChangesAsync(ct);
                return Results.Created($"/api/staff/schedules/{s.Id}", ScheduleDto.From(s));
            })
            .WithName("CreateSchedule")
            .ProducesValidationProblem();

        g.MapPost("/{id:int}/active", async (int id, SetActiveDto dto, ParkOpsDbContext db, CancellationToken ct) =>
            {
                var s = await db.MaintenanceSchedules.Include(x => x.Park).FirstOrDefaultAsync(x => x.Id == id, ct);
                if (s is null) return Results.NotFound();
                s.Active = dto.Active;
                await db.SaveChangesAsync(ct);
                return Results.Ok(ScheduleDto.From(s));
            })
            .WithName("SetScheduleActive");

        g.MapPost("/generate", (PreventiveMaintenanceService svc, CancellationToken ct) => svc.GenerateDueAsync(ct))
            .WithName("GenerateDueWork")
            .WithSummary("Create work orders for all schedules that are due now (normally hourly).");

        return g;
    }
}
