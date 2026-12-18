using Microsoft.EntityFrameworkCore;
using ParkOps.Api.Contracts;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Endpoints;

/// <summary>Anonymous endpoints used by the resident-facing app.</summary>
public static class PublicEndpoints
{
    public const string SubmitRateLimitPolicy = "public-submit";

    public static RouteGroupBuilder MapPublicEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api").WithTags("Public");

        g.MapPost("/requests", async (SubmitRequestDto dto, RequestService svc, CancellationToken ct) =>
            {
                var errors = dto.Validate();
                if (errors.Count > 0) return Results.ValidationProblem(errors);

                var result = await svc.SubmitAsync(dto, ct);
                return result.MergedWithExistingReport
                    ? Results.Ok(result)
                    : Results.Created($"/api/requests/{result.TrackingCode}", result);
            })
            .RequireRateLimiting(SubmitRateLimitPolicy)
            .WithName("SubmitRequest")
            .WithSummary("Report a park issue. Nearby reports of the same problem are merged.")
            .Produces<SubmitResultDto>(StatusCodes.Status201Created)
            .Produces<SubmitResultDto>()
            .ProducesValidationProblem()
            .Produces(StatusCodes.Status429TooManyRequests);

        g.MapGet("/requests/{trackingCode}", async (string trackingCode, RequestService svc, CancellationToken ct) =>
                await svc.GetPublicAsync(trackingCode, ct) is { } r ? Results.Ok(r) : Results.NotFound())
            .WithName("TrackRequest")
            .WithSummary("Check the status of a report by its tracking code.")
            .Produces<PublicRequestDto>()
            .Produces(StatusCodes.Status404NotFound);

        g.MapGet("/parks", async (ParkOpsDbContext db, CancellationToken ct) =>
            {
                var openCounts = await db.ServiceRequests.AsNoTracking()
                    .Where(r => r.ParkId != null && ServiceRequest.OpenStatuses.Contains(r.Status) && r.DuplicateOfId == null)
                    .GroupBy(r => r.ParkId!.Value)
                    .Select(gr => new { ParkId = gr.Key, Count = gr.Count() })
                    .ToDictionaryAsync(x => x.ParkId, x => x.Count, ct);

                var parks = await db.Parks.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
                return parks.Select(p => new ParkDto(p.Id, p.Name, p.District, p.AreaAcres,
                    p.Centroid.Latitude, p.Centroid.Longitude, openCounts.GetValueOrDefault(p.Id))).ToList();
            })
            .WithName("ListParks")
            .WithSummary("Parks with their open issue counts.");

        g.MapGet("/categories", () => Enum.GetNames<IssueCategory>())
            .WithName("ListCategories");

        return g;
    }
}
