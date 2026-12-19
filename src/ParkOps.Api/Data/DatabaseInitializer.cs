using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ParkOps.Api.Data;

/// <summary>
/// Applies EF Core migrations at startup. Databases created before migrations were introduced
/// (via EnsureCreated) are baselined: the initial migration is recorded as applied so later
/// migrations run on top instead of failing on existing tables.
/// </summary>
public static class DatabaseInitializer
{
    private const string InitialMigration = "20261219002757_InitialCreate";

    public static async Task MigrateAsync(ParkOpsDbContext db, ILogger logger, CancellationToken ct = default)
    {
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync(ct);
        try
        {
            if (await TableExistsAsync(conn, "ServiceRequests", ct) && !await TableExistsAsync(conn, "__EFMigrationsHistory", ct))
            {
                logger.LogWarning("Pre-migrations database detected; baselining at {Migration}", InitialMigration);
                var history = db.GetService<IHistoryRepository>();
                await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript(), ct);
                await db.Database.ExecuteSqlRawAsync(
                    history.GetInsertScript(new HistoryRow(InitialMigration, ProductInfo.GetVersion())), ct);
            }
        }
        finally
        {
            await conn.CloseAsync();
        }

        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        if (pending.Count > 0)
        {
            logger.LogInformation("Applying {Count} migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
            await db.Database.MigrateAsync(ct);
        }
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
    }

    private static async Task<bool> TableExistsAsync(System.Data.Common.DbConnection conn, string table, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
        var p = cmd.CreateParameter();
        p.ParameterName = "$name";
        p.Value = table;
        cmd.Parameters.Add(p);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
    }
}
