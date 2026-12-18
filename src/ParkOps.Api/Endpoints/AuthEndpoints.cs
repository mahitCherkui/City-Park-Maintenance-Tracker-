using ParkOps.Api.Contracts;
using ParkOps.Api.Services;

namespace ParkOps.Api.Endpoints;

public static class AuthEndpoints
{
    public const string LoginRateLimitPolicy = "login";

    public static RouteGroupBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/auth").WithTags("Auth");

        g.MapPost("/token", async (LoginDto dto, TokenService tokens, CancellationToken ct) =>
                string.IsNullOrWhiteSpace(dto.Username) || string.IsNullOrEmpty(dto.Password)
                    ? Results.ValidationProblem(new Dictionary<string, string[]> { ["Credentials"] = ["Username and password are required."] })
                    : await tokens.LoginAsync(dto, ct) is { } token
                        ? Results.Ok(token)
                        : Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid credentials"))
            .RequireRateLimiting(LoginRateLimitPolicy)
            .WithName("IssueToken")
            .WithSummary("Exchange staff credentials for a bearer token.")
            .Produces<TokenDto>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return g;
    }
}
