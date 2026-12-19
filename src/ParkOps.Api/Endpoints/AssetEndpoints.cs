using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ParkOps.Api.Contracts;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;
using ParkOps.Api.Services;

namespace ParkOps.Api.Endpoints;

/// <summary>Asset registry: what the department maintains and how often each thing fails.</summary>
public static class AssetEndpoints
{
    public static void MapAssetEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/staff/assets").WithTags("Assets").RequireAuthorization(StaffEndpoints.StaffPolicy);

        g.MapGet("/", async (int? parkId, AssetKind? kind, bool? replacementOnly, bool? includeRetired,
                ParkOpsDbContext db, AssetReliabilityService reliability, CancellationToken ct) =>
            {
                var q = db.Assets.AsNoTracking().Include(a => a.Park).AsQueryable();
                if (includeRetired != true) q = q.Where(a => a.Active);
                if (parkId is { } p) q = q.Where(a => a.ParkId == p);
                if (kind is { } k) q = q.Where(a => a.Kind == k);
                var assets = await q.OrderBy(a => a.Tag).ToListAsync(ct);
                var stats = await reliability.ForAssetsAsync(assets.Select(a => a.Id).ToList(), ct);
                return assets.Select(a => AssetDto.From(a, stats[a.Id]))
                    .Where(a => replacementOnly != true || a.Reliability.ReplacementCandidate)
                    .OrderByDescending(a => a.Reliability.FailuresInReplacementWindow).ThenBy(a => a.Tag)
                    .ToList();
            })
            .WithSummary("Assets with reliability metrics; worst first");

        g.MapGet("/{id:int}", async (int id, ParkOpsDbContext db, AssetReliabilityService reliability, CancellationToken ct) =>
            {
                var a = await db.Assets.AsNoTracking().Include(x => x.Park).FirstOrDefaultAsync(x => x.Id == id, ct);
                if (a is null) return Results.NotFound();
                var stats = await reliability.ForAssetsAsync([a.Id], ct);
                var history = await db.ServiceRequests.AsNoTracking()
                    .Where(r => r.AssetId == id && r.DuplicateOfId == null)
                    .OrderByDescending(r => r.CreatedAtUtc).Take(100)
                    .Select(r => new AssetFailureDto(r.Id, r.TrackingCode, r.Category, r.Status, r.CreatedAtUtc, r.ResolvedAtUtc, r.ResolutionNotes))
                    .ToListAsync(ct);
                return Results.Ok(new AssetDetailDto(AssetDto.From(a, stats[a.Id]), history));
            });

        g.MapPost("/", async (CreateAssetDto dto, ParkOpsDbContext db, AssetReliabilityService reliability, CancellationToken ct) =>
            {
                var errors = dto.Validate();
                if (errors.Count > 0) return Results.ValidationProblem(errors);
                var park = await db.Parks.FirstOrDefaultAsync(p => p.Id == dto.ParkId, ct);
                if (park is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["ParkId"] = ["Unknown park."] });
                var tag = dto.Tag.Trim().ToUpperInvariant();
                if (await db.Assets.AnyAsync(a => a.Tag == tag, ct))
                    return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: $"Tag {tag} is already in use.");

                var asset = new Asset
                {
                    ParkId = park.Id, Park = park, Kind = dto.Kind, Tag = tag, Name = dto.Name.Trim(),
                    Latitude = dto.Latitude, Longitude = dto.Longitude, InstalledOn = dto.InstalledOn, Notes = dto.Notes?.Trim()
                };
                db.Assets.Add(asset);
                await db.SaveChangesAsync(ct);
                var stats = await reliability.ForAssetsAsync([asset.Id], ct);
                return Results.Created($"/api/staff/assets/{asset.Id}", AssetDto.From(asset, stats[asset.Id]));
            })
            .RequireAuthorization(StaffEndpoints.SupervisorPolicy);

        g.MapPost("/{id:int}/retire", async (int id, ParkOpsDbContext db, [FromKeyedServices(Clocks.Domain)] TimeProvider clock, CancellationToken ct) =>
            {
                var a = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (a is null) return Results.NotFound();
                a.Active = false;
                a.RetiredAtUtc ??= clock.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(ct);
                return Results.NoContent();
            })
            .RequireAuthorization(StaffEndpoints.SupervisorPolicy)
            .WithSummary("Retire a replaced or removed asset; its history is kept");

        app.MapPost("/api/staff/requests/{id:guid}/asset",
                (Guid id, LinkAssetDto dto, RequestService svc, ClaimsPrincipal user, CancellationToken ct) =>
                    svc.LinkAssetAsync(id, dto, TokenService.ActorFrom(user), ct))
            .WithTags("Staff").RequireAuthorization(StaffEndpoints.StaffPolicy)
            .WithSummary("Link a request to the asset it is about, or unlink with assetId null");
    }
}
