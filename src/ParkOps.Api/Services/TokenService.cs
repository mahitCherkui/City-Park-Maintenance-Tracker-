using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ParkOps.Api.Contracts;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Services;

public sealed class TokenService(ParkOpsDbContext db, IOptions<JwtOptions> options)
{
    public const string CrewClaim = "crew_id";
    private static readonly PasswordHasher<StaffUser> Hasher = new();
    private readonly JwtOptions _o = options.Value;

    public async Task<TokenDto?> LoginAsync(LoginDto dto, CancellationToken ct)
    {
        var user = await db.StaffUsers.FirstOrDefaultAsync(u => u.Username == dto.Username && u.Active, ct);
        if (user is null)
        {
            // Burn comparable time so response latency does not reveal valid usernames.
            Hasher.VerifyHashedPassword(new StaffUser(), DummyHash, dto.Password ?? "");
            return null;
        }

        var result = Hasher.VerifyHashedPassword(user, user.PasswordHash, dto.Password ?? "");
        if (result == PasswordVerificationResult.Failed) return null;
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = Hasher.HashPassword(user, dto.Password!);
            await db.SaveChangesAsync(ct);
        }

        // Token lifetimes are validated by JwtBearer against the wall clock, so mint them with it too.
        var now = DateTime.UtcNow;
        var expires = now.Add(_o.Lifetime);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.UniqueName, user.Username),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role),
        };
        if (user.CrewId is { } crewId) claims.Add(new Claim(CrewClaim, crewId.ToString()));

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = _o.Issuer,
            Audience = _o.Audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = now,
            IssuedAt = now,
            Expires = expires,
            SigningCredentials = new SigningCredentials(SigningKey(_o), SecurityAlgorithms.HmacSha256),
        };
        var token = new JsonWebTokenHandler().CreateToken(descriptor);
        return new TokenDto(token, expires, user.Role, user.DisplayName);
    }

    public static SymmetricSecurityKey SigningKey(JwtOptions o)
    {
        var bytes = Encoding.UTF8.GetBytes(o.SigningKey);
        if (bytes.Length < 32)
            throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes. Set it via configuration or the Jwt__SigningKey environment variable.");
        return new SymmetricSecurityKey(bytes);
    }

    private static readonly string DummyHash = Hasher.HashPassword(new StaffUser(), Guid.NewGuid().ToString());

    public static StaffActor ActorFrom(ClaimsPrincipal user) => new(
        user.Identity?.Name ?? "unknown",
        user.FindFirstValue(ClaimTypes.Role) ?? StaffRoles.Staff,
        int.TryParse(user.FindFirstValue(CrewClaim), out var c) ? c : null);
}
