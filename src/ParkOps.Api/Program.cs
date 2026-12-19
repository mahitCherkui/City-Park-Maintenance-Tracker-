using System.Security.Claims;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using ParkOps.Api.Data;
using ParkOps.Api.Domain;
using ParkOps.Api.Endpoints;
using ParkOps.Api.Infrastructure;
using ParkOps.Api.Services;

var builder = WebApplication.CreateBuilder(args);

if (!builder.Environment.IsDevelopment())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(o =>
    {
        o.IncludeScopes = true;
        o.UseUtcTimestamp = true;
        o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
    });
}

// ---- Options -------------------------------------------------------------------------------
builder.Services.Configure<SlaOptions>(builder.Configuration.GetSection(SlaOptions.Section));
builder.Services.Configure<DuplicateDetectionOptions>(builder.Configuration.GetSection(DuplicateDetectionOptions.Section));
builder.Services.Configure<DispatcherOptions>(builder.Configuration.GetSection(DispatcherOptions.Section));
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.Section));
var jwt = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();

// ---- Data ----------------------------------------------------------------------------------
builder.Services.AddDbContext<ParkOpsDbContext>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("ParkOps") ?? "Data Source=parkops.db"));

// ---- Domain services -----------------------------------------------------------------------
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddKeyedSingleton(Clocks.Domain, TimeProvider.System);
builder.Services.AddMemoryCache();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ParkLocator>();
builder.Services.AddScoped<DuplicateDetector>();
builder.Services.AddScoped<SlaPolicy>();
builder.Services.AddScoped<RequestService>();
builder.Services.AddScoped<RoutePlanner>();
builder.Services.AddScoped<CrewRecommender>();
builder.Services.AddScoped<PreventiveMaintenanceService>();
builder.Services.Configure<PreventiveMaintenanceOptions>(builder.Configuration.GetSection(PreventiveMaintenanceOptions.Section));
builder.Services.Configure<NotificationOptions>(builder.Configuration.GetSection(NotificationOptions.Section));
builder.Services.AddScoped<NotificationQueue>();
builder.Services.Configure<AssetOptions>(builder.Configuration.GetSection(AssetOptions.Section));
builder.Services.AddScoped<AssetLinker>();
builder.Services.AddScoped<AssetReliabilityService>();
if (builder.Configuration.GetValue("PreventiveMaintenance:Enabled", true))
{
    builder.Services.AddHostedService<PreventiveMaintenanceWorker>();
}
builder.Services.AddScoped<AnalyticsService>();
builder.Services.AddScoped<TokenService>();
builder.Services.AddSingleton<SlaMonitorService>();
if (builder.Configuration.GetValue("Sla:MonitorEnabled", true))
{
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SlaMonitorService>());
}

// Go dispatcher: timeouts, retries with jitter and a circuit breaker via the standard resilience pipeline.
builder.Services.AddTransient<CorrelationIdHandler>();
builder.Services.AddHttpClient<DispatchClient>((sp, http) =>
    {
        var url = builder.Configuration[$"{DispatcherOptions.Section}:BaseUrl"] ?? "http://localhost:8081";
        http.BaseAddress = new Uri(url);
    })
    .AddHttpMessageHandler<CorrelationIdHandler>()
    .AddStandardResilienceHandler(o =>
    {
        o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(5);
        o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(15);
        o.Retry.MaxRetryAttempts = 2;
        o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
    });

// ---- API plumbing --------------------------------------------------------------------------
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});
builder.Services.AddProblemDetails(o =>
    o.CustomizeProblemDetails = ctx => ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.AddExceptionHandler<ProblemExceptionHandler>();
builder.Services.AddOpenApi();

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // Caddy runs as a sibling container on the private compose network.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    if (origins.Length > 0) p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod();
}));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    var permits = builder.Configuration.GetValue("RateLimiting:SubmitPerMinute", 10);
    var loginPermits = builder.Configuration.GetValue("RateLimiting:LoginPerMinute", 5);
    o.AddPolicy(PublicEndpoints.SubmitRateLimitPolicy, http => RateLimitPartition.GetSlidingWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueLimit = 0
        }));
    o.AddPolicy(AuthEndpoints.LoginRateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = loginPermits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

// ---- AuthN / AuthZ -------------------------------------------------------------------------
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = TokenService.SigningKey(jwt),
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromMinutes(1),
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = ClaimTypes.Role,
        };
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(StaffEndpoints.StaffPolicy, p => p.RequireRole(StaffRoles.Staff, StaffRoles.Supervisor))
    .AddPolicy(StaffEndpoints.SupervisorPolicy, p => p.RequireRole(StaffRoles.Supervisor));

// ---- Health --------------------------------------------------------------------------------
builder.Services.AddHealthChecks()
    .AddDbContextCheck<ParkOpsDbContext>("database", tags: ["ready"])
    .AddCheck<DispatcherHealthCheck>("dispatcher", failureStatus: HealthStatus.Degraded, tags: ["ready"], timeout: TimeSpan.FromSeconds(3));

var app = builder.Build();

// ---- Database bootstrap --------------------------------------------------------------------
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ParkOpsDbContext>();
    await DatabaseInitializer.MigrateAsync(db, app.Logger);
    await DbSeeder.SeedAsync(db, app.Configuration, app.Logger);
}

// ---- Pipeline ------------------------------------------------------------------------------
app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseBlazorFrameworkFiles("/ops"); // supervisor dashboard (ParkOps.Ops, Blazor WebAssembly)
app.UseStaticFiles();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapOpenApi();
app.MapPublicEndpoints();
app.MapAuthEndpoints();
app.MapStaffEndpoints();
app.MapScheduleEndpoints();
app.MapInternalEndpoints();
app.MapAssetEndpoints();
// Client-side routes of the dashboard (e.g. /ops/schedules) all load its index.html.
app.MapFallbackToFile("/ops/{*path:nonfile}", "ops/index.html");

// Liveness: the process is up. Readiness: DB reachable (dispatcher outage only degrades).
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = c => c.Tags.Contains("ready"),
    ResponseWriter = HealthResponseWriter.WriteAsync
});
app.MapGet("/version", () => new
{
    version = app.Configuration["App:Version"] ?? "dev",
    commit = app.Configuration["App:Commit"] ?? "local"
}).WithTags("Ops");

app.Run();

public partial class Program;
