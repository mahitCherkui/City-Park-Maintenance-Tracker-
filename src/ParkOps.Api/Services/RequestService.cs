using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using ParkOps.Api.Contracts;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;
using ParkOps.Api.Infrastructure;

namespace ParkOps.Api.Services;

/// <summary>Use cases for the service request lifecycle: intake, triage, assignment, resolution.</summary>
public sealed class RequestService(
    ParkOpsDbContext db,
    ParkLocator parks,
    DuplicateDetector duplicates,
    AssetLinker assets,
    SlaPolicy sla,
    [FromKeyedServices(Clocks.Domain)] TimeProvider clock,
    ILogger<RequestService> logger)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private const int MaxSubmitAttempts = 4;

    /// <summary>
    /// Files a resident report. When several people report the same problem at once, their merges
    /// race on the request's concurrency stamp; a resident must never lose a report to that, so the
    /// submission is retried from a clean state (re-running duplicate detection) a few times.
    /// </summary>
    public async Task<SubmitResultDto> SubmitAsync(SubmitRequestDto dto, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SubmitOnceAsync(dto, ct);
            }
            catch (DbUpdateException ex) when (attempt < MaxSubmitAttempts)
            {
                db.ChangeTracker.Clear();
                logger.LogInformation("Submission collided with a concurrent update (attempt {Attempt}): {Error}", attempt, ex.GetType().Name);
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(5, 25) * attempt), ct);
            }
        }
    }

    private async Task<SubmitResultDto> SubmitOnceAsync(SubmitRequestDto dto, CancellationToken ct)
    {
        var point = new GeoPoint(dto.Latitude, dto.Longitude);
        var now = Now;

        var existing = await duplicates.FindAsync(dto.Category, point, ct);
        if (existing is not null)
        {
            existing.ReportCount++;
            if (dto.IsSafetyHazard && !existing.IsSafetyHazard)
            {
                // A new reporter flagged a hazard: tighten the SLA, never loosen it.
                existing.IsSafetyHazard = true;
                var tightened = sla.DueAt(existing.Category, true, existing.CreatedAtUtc);
                if (tightened < existing.SlaDueAtUtc) existing.SlaDueAtUtc = tightened;
            }
            existing.PriorityScore = PriorityCalculator.Score(existing, now);
            existing.Events.Add(new RequestEvent
            {
                Type = RequestEventTypes.DuplicateReport,
                Note = $"Additional report #{existing.ReportCount}",
                AtUtc = now
            });
            await db.Entry(existing).Reference(r => r.Park).LoadAsync(ct);
            NotificationOutbox.Subscribe(db, existing, dto.ReporterContact, existing.Park?.Name, merged: true, now);
            await db.SaveChangesAsync(ct);

            logger.LogInformation("Merged report into {TrackingCode} (now {Count} reports)", existing.TrackingCode, existing.ReportCount);
            return new SubmitResultDto(existing.TrackingCode, existing.Status, true, existing.Park?.Name, existing.SlaDueAtUtc);
        }

        var parkId = await parks.FindParkIdAsync(point, ct);
        var asset = await assets.FindAsync(dto.Category, point, ct);
        var request = new ServiceRequest
        {
            TrackingCode = TrackingCode.New(),
            Category = dto.Category,
            Description = dto.Description.Trim(),
            Latitude = dto.Latitude,
            Longitude = dto.Longitude,
            IsSafetyHazard = dto.IsSafetyHazard,
            ReporterContact = string.IsNullOrWhiteSpace(dto.ReporterContact) ? null : dto.ReporterContact.Trim(),
            ParkId = parkId ?? asset?.ParkId,
            AssetId = asset?.Id,
            CreatedAtUtc = now,
            SlaDueAtUtc = sla.DueAt(dto.Category, dto.IsSafetyHazard, now),
        };
        request.PriorityScore = PriorityCalculator.Score(request, now);
        request.Events.Add(new RequestEvent
        {
            Type = RequestEventTypes.Created,
            ToStatus = RequestStatus.Submitted,
            Actor = "resident",
            AtUtc = now
        });

        var parkName = parkId is null ? null : await db.Parks.Where(p => p.Id == parkId).Select(p => p.Name).FirstOrDefaultAsync(ct);
        db.ServiceRequests.Add(request);
        NotificationOutbox.Subscribe(db, request, request.ReporterContact, parkName, merged: false, now);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("New {Category} request {TrackingCode} in {Park}, priority {Priority}",
            request.Category, request.TrackingCode, parkName ?? "(outside park boundaries)", request.PriorityScore);

        return new SubmitResultDto(request.TrackingCode, request.Status, false, parkName, request.SlaDueAtUtc);
    }

    public async Task<PublicRequestDto?> GetPublicAsync(string trackingCode, CancellationToken ct)
    {
        var r = await db.ServiceRequests.AsNoTracking()
            .Include(x => x.Park)
            .Include(x => x.Events)
            .FirstOrDefaultAsync(x => x.TrackingCode == trackingCode.ToUpperInvariant(), ct);
        if (r is null) return null;

        // A report that was folded into another shows the primary's progress.
        if (r.DuplicateOfId is { } primaryId)
        {
            var primary = await db.ServiceRequests.AsNoTracking().Include(x => x.Park).Include(x => x.Events)
                .FirstOrDefaultAsync(x => x.Id == primaryId, ct);
            if (primary is not null) r = primary;
        }

        var timeline = r.Events
            .Where(e => e.Type is RequestEventTypes.Created or RequestEventTypes.StatusChanged)
            .OrderBy(e => e.AtUtc)
            .Select(e => new TimelineEntryDto(e.Type, e.ToStatus, e.AtUtc))
            .ToList();

        return new PublicRequestDto(r.TrackingCode, r.Category, r.Status, r.Park?.Name, r.ReportCount,
            r.CreatedAtUtc, r.UpdatedAtUtc, r.ResolvedAtUtc, timeline);
    }

    public async Task<PagedResult<StaffRequestDto>> SearchAsync(
        RequestStatus? status, IssueCategory? category, int? parkId, int? crewId, bool? breached, bool openOnly,
        int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 200);

        var q = db.ServiceRequests.AsNoTracking().Include(r => r.Park).Include(r => r.AssignedCrew).Include(r => r.Asset).AsQueryable();
        if (status is { } s) q = q.Where(r => r.Status == s);
        else if (openOnly) q = q.Where(r => ServiceRequest.OpenStatuses.Contains(r.Status));
        if (category is { } c) q = q.Where(r => r.Category == c);
        if (parkId is { } p) q = q.Where(r => r.ParkId == p);
        if (crewId is { } cr) q = q.Where(r => r.AssignedCrewId == cr);
        if (breached is { } b) q = q.Where(r => r.SlaBreached == b);

        var total = await q.CountAsync(ct);
        var items = await q
            .OrderByDescending(r => r.PriorityScore)
            .ThenBy(r => r.SlaDueAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<StaffRequestDto>(items.Select(StaffRequestDto.From).ToList(), page, pageSize, total);
    }

    public async Task<StaffRequestDto> GetStaffAsync(Guid id, CancellationToken ct)
    {
        var r = await LoadAsync(id, ct);
        return StaffRequestDto.From(r);
    }

    public async Task<IReadOnlyList<RequestEventDto>> HistoryAsync(Guid id, CancellationToken ct)
    {
        if (!await db.ServiceRequests.AnyAsync(r => r.Id == id, ct)) throw DomainException.NotFound("Request");
        return await db.RequestEvents.AsNoTracking()
            .Where(e => e.ServiceRequestId == id)
            .OrderBy(e => e.AtUtc).ThenBy(e => e.Id)
            .Select(e => new RequestEventDto(e.Type, e.FromStatus, e.ToStatus, e.Actor, e.Note, e.AtUtc))
            .ToListAsync(ct);
    }

    public async Task<StaffRequestDto> ChangeStatusAsync(Guid id, ChangeStatusDto dto, StaffActor actor, CancellationToken ct)
    {
        var r = await LoadAsync(id, ct);
        EnsureFresh(r, dto.ConcurrencyStamp);

        var from = r.Status;
        var to = dto.Status;
        if (!StatusWorkflow.CanTransition(from, to))
            throw DomainException.Conflict($"Cannot move a request from {from} to {to}. Allowed: {string.Join(", ", StatusWorkflow.NextStates(from))}.");
        if (StatusWorkflow.RequiresSupervisor(from, to) && !actor.IsSupervisor)
            throw DomainException.Forbidden($"Only a supervisor can move a request from {from} to {to}.");
        if (to == RequestStatus.Resolved && string.IsNullOrWhiteSpace(dto.Note))
            throw DomainException.Invalid("Resolving a request requires a note describing the work done.");
        if (to == RequestStatus.Assigned && r.AssignedCrewId is null)
            throw DomainException.Invalid("Use the assign endpoint to pick a crew.");
        if (to == RequestStatus.Duplicate)
        {
            if (dto.DuplicateOfId is not { } primaryId || primaryId == r.Id)
                throw DomainException.Invalid("Marking a duplicate requires duplicateOfId of a different request.");
            var primary = await db.ServiceRequests.FirstOrDefaultAsync(x => x.Id == primaryId, ct)
                          ?? throw DomainException.NotFound("Primary request");
            if (primary.DuplicateOfId is not null) throw DomainException.Invalid("The target is itself a duplicate.");
            r.DuplicateOfId = primary.Id;
            primary.ReportCount += r.ReportCount;
            primary.PriorityScore = PriorityCalculator.Score(primary, Now);
        }

        r.Status = to;
        if (to == RequestStatus.Resolved)
        {
            r.ResolvedAtUtc = Now;
            r.ResolutionNotes = dto.Note!.Trim();
        }
        else if (from == RequestStatus.Resolved)
        {
            r.ResolvedAtUtc = null; // re-opened
        }
        if (to == RequestStatus.Triaged && from == RequestStatus.Assigned) r.AssignedCrewId = null;

        await NotificationOutbox.EnqueueStatusChangeAsync(db, r, to, Now, ct);
        r.Events.Add(new RequestEvent
        {
            Type = RequestEventTypes.StatusChanged,
            FromStatus = from,
            ToStatus = to,
            Actor = actor.Username,
            Note = dto.Note,
            AtUtc = Now
        });
        await db.SaveChangesAsync(ct);
        return StaffRequestDto.From(r);
    }

    public async Task<StaffRequestDto> AssignAsync(Guid id, AssignCrewDto dto, StaffActor actor, CancellationToken ct)
    {
        var r = await LoadAsync(id, ct);
        EnsureFresh(r, dto.ConcurrencyStamp);

        if (!r.IsOpen) throw DomainException.Conflict($"Cannot assign a request that is {r.Status}.");
        var crew = await db.Crews.FirstOrDefaultAsync(c => c.Id == dto.CrewId && c.Active, ct)
                   ?? throw DomainException.NotFound("Crew");
        if (!crew.Skills.Contains(r.Category))
            throw DomainException.Invalid($"{crew.Name} is not equipped for {r.Category} work.");

        var from = r.Status;
        r.AssignedCrewId = crew.Id;
        r.AssignedCrew = crew;
        if (r.Status is RequestStatus.Submitted or RequestStatus.Triaged) r.Status = RequestStatus.Assigned;

        if (from != r.Status) await NotificationOutbox.EnqueueStatusChangeAsync(db, r, r.Status, Now, ct);
        r.Events.Add(new RequestEvent
        {
            Type = RequestEventTypes.Assigned,
            FromStatus = from,
            ToStatus = r.Status,
            Actor = actor.Username,
            Note = string.IsNullOrWhiteSpace(dto.Note) ? $"Assigned to {crew.Name}" : dto.Note,
            AtUtc = Now
        });
        await db.SaveChangesAsync(ct);
        return StaffRequestDto.From(r);
    }

    /// <summary>Links a request to the asset it is about (or unlinks it), correcting or adding to the auto-link.</summary>
    public async Task<StaffRequestDto> LinkAssetAsync(Guid id, LinkAssetDto dto, StaffActor actor, CancellationToken ct)
    {
        var r = await LoadAsync(id, ct);
        EnsureFresh(r, dto.ConcurrencyStamp);
        if (r.AssetId == dto.AssetId) return StaffRequestDto.From(r);

        Asset? asset = null;
        if (dto.AssetId is { } assetId)
        {
            asset = await db.Assets.FirstOrDefaultAsync(a => a.Id == assetId, ct) ?? throw DomainException.NotFound("Asset");
            if (!asset.Active) throw DomainException.Conflict($"{asset.Tag} has been retired.");
            if (!Asset.CategoriesFor(asset.Kind).Contains(r.Category))
                throw DomainException.Invalid($"A {r.Category} report can't be caused by a {asset.Kind}.");
        }
        var previous = r.Asset?.Tag;
        r.AssetId = asset?.Id;
        r.Asset = asset;
        r.Events.Add(new RequestEvent
        {
            Type = RequestEventTypes.AssetLinked,
            Actor = actor.Username,
            Note = asset is null ? $"Unlinked from {previous}" : $"Linked to {asset.Tag} {asset.Name}" + (previous is null ? "" : $" (was {previous})"),
            AtUtc = Now
        });
        await db.SaveChangesAsync(ct);
        return StaffRequestDto.From(r);
    }

    private async Task<ServiceRequest> LoadAsync(Guid id, CancellationToken ct) =>
        await db.ServiceRequests.Include(r => r.Park).Include(r => r.AssignedCrew).Include(r => r.Asset).FirstOrDefaultAsync(r => r.Id == id, ct)
        ?? throw DomainException.NotFound("Request");

    private static void EnsureFresh(ServiceRequest r, Guid? stamp)
    {
        if (stamp is { } s && s != r.ConcurrencyStamp)
            throw DomainException.Conflict("The request changed since you loaded it. Reload and try again.");
    }
}

public sealed record StaffActor(string Username, string Role, int? CrewId)
{
    public bool IsSupervisor => Role == StaffRoles.Supervisor;
}
