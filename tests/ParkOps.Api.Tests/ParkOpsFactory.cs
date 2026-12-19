using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using ParkOps.Api.Contracts;
using ParkOps.Api.Services;

namespace ParkOps.Api.Tests;

/// <summary>
/// Boots the real API against a throwaway SQLite file, with a controllable clock and
/// the Go dispatcher pointed at a closed port (exercising the fallback path).
/// </summary>
public sealed class ParkOpsFactory : WebApplicationFactory<Program>
{
    public const string Password = "Test!Passw0rd";
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"parkops-test-{Guid.NewGuid():N}.db");

    public const string InternalToken = "test-internal-token-0123456789";
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseStaticWebAssets(); // serve the Blazor dashboard from its build output, as in Development
        builder.UseSetting("ConnectionStrings:ParkOps", $"Data Source={_dbPath}");
        builder.UseSetting("Jwt:SigningKey", "test-signing-key-that-is-at-least-32-bytes-long");
        builder.UseSetting("Seed:StaffPassword", Password);
        builder.UseSetting("Notifications:InternalToken", InternalToken);
        builder.UseSetting("Dispatcher:BaseUrl", "http://127.0.0.1:9");
        builder.UseSetting("Sla:MonitorEnabled", "false");
        builder.UseSetting("PreventiveMaintenance:Enabled", "false");
        builder.UseSetting("RateLimiting:SubmitPerMinute", "1000");
        builder.UseSetting("RateLimiting:LoginPerMinute", "1000");

        builder.ConfigureServices(services =>
        {
            var existing = services.Single(d => d.IsKeyedService && Equals(d.ServiceKey, Clocks.Domain) && d.ServiceType == typeof(TimeProvider));
            services.Remove(existing);
            services.AddKeyedSingleton<TimeProvider>(Clocks.Domain, Clock);
        });
    }

    public async Task<HttpClient> StaffClientAsync(string username = "supervisor")
    {
        var client = CreateClient();
        var resp = await client.PostAsJsonAsync("/api/auth/token", new LoginDto(username, Password));
        resp.EnsureSuccessStatusCode();
        var token = await resp.Content.ReadFromJsonAsync<TokenDto>(TestJson.Options);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(_dbPath + suffix); } catch (IOException) { /* best effort */ }
        }
    }
}

public static class TestJson
{
    public static readonly System.Text.Json.JsonSerializerOptions Options = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };
}
