using Microsoft.Extensions.Options;
using ParkOps.Api.Contracts;
using ParkOps.Api.Services;

namespace ParkOps.Api.Endpoints;

/// <summary>
/// Service-to-service API used by the Go notifier. Authenticated with a shared token, blocked at
/// the edge proxy, and excluded from the public OpenAPI document.
/// </summary>
public static class InternalEndpoints
{
    public const string TokenHeader = "X-Internal-Token";

    public static void MapInternalEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/internal/notifications")
            .ExcludeFromDescription()
            .AddEndpointFilter(async (ctx, next) =>
            {
                var opts = ctx.HttpContext.RequestServices.GetRequiredService<IOptions<NotificationOptions>>().Value;
                return opts.TokenMatches(ctx.HttpContext.Request.Headers[TokenHeader])
                    ? await next(ctx)
                    : Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid internal token");
            });

        g.MapPost("/claim", async (ClaimRequestDto? body, NotificationQueue queue, CancellationToken ct) =>
        {
            var batch = await queue.ClaimAsync(body?.Max ?? 20, ct);
            return Results.Ok(batch.Select(OutboxMessageDto.From));
        });

        g.MapPost("/{id:long}/result", async (long id, DeliveryResultDto body, NotificationQueue queue, CancellationToken ct) =>
        {
            var n = await queue.CompleteAsync(id, new DeliveryResult(body.Success, body.ProviderMessageId, body.Error, body.Permanent), ct);
            return n is null ? Results.NotFound() : Results.Ok(new { n.Id, Status = n.Status.ToString(), n.Attempts, n.NextAttemptAtUtc });
        });

        g.MapGet("/stats", async (NotificationQueue queue, CancellationToken ct) => Results.Ok(await queue.CountsAsync(ct)));
    }
}
