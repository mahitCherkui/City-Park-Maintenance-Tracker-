using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ParkOps.Api.Data;

namespace ParkOps.Api.Tests;

public class DatabaseInitializerTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"parkops-mig-{Guid.NewGuid():N}.db");

    private ParkOpsDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ParkOpsDbContext>().UseSqlite($"Data Source={_path};Pooling=False").Options);

    [Fact]
    public async Task Fresh_database_gets_all_migrations()
    {
        await using var db = NewContext();
        await DatabaseInitializer.MigrateAsync(db, NullLogger.Instance);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, await db.ServiceRequests.CountAsync());
    }

    [Fact]
    public async Task Legacy_ensure_created_database_is_baselined_and_keeps_data()
    {
        await using (var legacy = NewContext())
        {
            await legacy.Database.EnsureCreatedAsync();
            legacy.Parks.Add(new Domain.Park { Name = "Legacy Park", District = "Old Town" });
            await legacy.SaveChangesAsync();
        }

        await using var db = NewContext();
        await DatabaseInitializer.MigrateAsync(db, NullLogger.Instance);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.True(await db.Parks.AnyAsync(p => p.Name == "Legacy Park"));
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try { File.Delete(_path + suffix); } catch (IOException) { }
        }
    }
}
