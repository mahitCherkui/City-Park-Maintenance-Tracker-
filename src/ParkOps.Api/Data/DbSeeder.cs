using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Data;

/// <summary>
/// Seeds reference data (parks, crews) and, when a bootstrap password is configured,
/// initial staff accounts. Idempotent: safe to run on every start.
/// </summary>
public static class DbSeeder
{
    public static async Task SeedAsync(ParkOpsDbContext db, IConfiguration config, ILogger logger, CancellationToken ct = default)
    {
        if (!await db.Parks.AnyAsync(ct))
        {
            db.Parks.AddRange(SeedParks());
            logger.LogInformation("Seeded parks");
        }

        if (!await db.Crews.AnyAsync(ct))
        {
            db.Crews.AddRange(
                new Crew
                {
                    Name = "North Grounds Crew",
                    Skills = new HashSet<IssueCategory> { IssueCategory.Litter, IssueCategory.Vegetation, IssueCategory.Irrigation, IssueCategory.Graffiti, IssueCategory.Other },
                    DepotLatitude = 40.0180, DepotLongitude = -105.2760, ShiftMinutes = 480
                },
                new Crew
                {
                    Name = "Facilities & Electrical",
                    Skills = new HashSet<IssueCategory> { IssueCategory.Lighting, IssueCategory.Restroom, IssueCategory.BrokenPlayEquipment, IssueCategory.Vandalism },
                    DepotLatitude = 40.0090, DepotLongitude = -105.2720, ShiftMinutes = 480
                },
                new Crew
                {
                    Name = "Forestry & Trails",
                    Skills = new HashSet<IssueCategory> { IssueCategory.FallenTree, IssueCategory.TrailDamage, IssueCategory.Vegetation },
                    DepotLatitude = 40.0310, DepotLongitude = -105.2800, ShiftMinutes = 600
                });
            logger.LogInformation("Seeded crews");
        }
        await db.SaveChangesAsync(ct);

        if (!await db.Assets.AnyAsync(ct))
        {
            var byName = await db.Parks.ToDictionaryAsync(p => p.Name, ct);
            void Add(string park, AssetKind kind, string tag, string name, double lat, double lon, int? year = null)
            {
                if (byName.TryGetValue(park, out var p))
                    db.Assets.Add(new Asset { ParkId = p.Id, Kind = kind, Tag = tag, Name = name, Latitude = lat, Longitude = lon,
                        InstalledOn = year is { } y ? new DateOnly(y, 5, 1) : null });
            }
            Add("Riverside Park", AssetKind.LightPole, "RP-L01", "River path light, west bridge", 40.0125, -105.2750, 2009);
            Add("Riverside Park", AssetKind.LightPole, "RP-L02", "River path light, fountain", 40.0128, -105.2735, 2009);
            Add("Riverside Park", AssetKind.LightPole, "RP-L03", "Parking lot light", 40.0110, -105.2790, 2016);
            Add("Riverside Park", AssetKind.IrrigationController, "RP-IC1", "Irrigation controller, north lawn", 40.0142, -105.2760, 2018);
            Add("Riverside Park", AssetKind.DrinkingFountain, "RP-DF1", "Drinking fountain by playground", 40.0120, -105.2720, 2012);
            Add("Oak Hollow Playground", AssetKind.PlayStructure, "OH-P01", "Toddler play structure", 40.0215, -105.2630, 2014);
            Add("Oak Hollow Playground", AssetKind.PlayStructure, "OH-P02", "Swing set (6 bays)", 40.0218, -105.2615, 2011);
            Add("Oak Hollow Playground", AssetKind.Bench, "OH-B01", "Bench row, east lawn", 40.0210, -105.2608, 2019);
            Add("Civic Commons", AssetKind.Restroom, "CC-R01", "Public restroom", 40.0070, -105.2735, 2005);
            Add("Civic Commons", AssetKind.LightPole, "CC-L01", "Plaza light", 40.0060, -105.2740, 2020);
            Add("Summit Trail Greenway", AssetKind.TrailSegment, "ST-T01", "Trail segment, mile 0-1", 40.0310, -105.2950);
            Add("Summit Trail Greenway", AssetKind.TrailSegment, "ST-T02", "Trail segment, mile 1-2", 40.0310, -105.2800);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Seeded assets");
        }

        if (!await db.MaintenanceSchedules.AnyAsync(ct))
        {
            var parks = await db.Parks.ToDictionaryAsync(p => p.Name, ct);
            var start = DateTime.UtcNow.Date.AddDays(3);
            if (parks.TryGetValue("Oak Hollow Playground", out var oak))
                db.MaintenanceSchedules.Add(new MaintenanceSchedule
                {
                    ParkId = oak.Id, Category = IssueCategory.BrokenPlayEquipment, IntervalDays = 30, NextDueUtc = start,
                    Title = "Monthly playground safety inspection",
                    Instructions = "Check fall surfacing depth, fasteners, chains and pinch points per ASTM F1487."
                });
            if (parks.TryGetValue("Riverside Park", out var river))
                db.MaintenanceSchedules.Add(new MaintenanceSchedule
                {
                    ParkId = river.Id, Category = IssueCategory.Irrigation, IntervalDays = 14, NextDueUtc = start.AddDays(2),
                    Title = "Irrigation zone walk", Instructions = "Run each zone, fix broken heads, adjust coverage."
                });
            if (parks.TryGetValue("Civic Commons", out var civic))
                db.MaintenanceSchedules.Add(new MaintenanceSchedule
                {
                    ParkId = civic.Id, Category = IssueCategory.Restroom, IntervalDays = 7, NextDueUtc = start, LeadDays = 1,
                    Title = "Restroom deep clean", Instructions = "Full sanitize, restock, check fixtures and locks."
                });
            await db.SaveChangesAsync(ct);
        }

        var bootstrapPassword = config["Seed:StaffPassword"];
        if (!string.IsNullOrWhiteSpace(bootstrapPassword) && !await db.StaffUsers.AnyAsync(ct))
        {
            var hasher = new PasswordHasher<StaffUser>();
            var facilities = await db.Crews.FirstAsync(c => c.Name == "Facilities & Electrical", ct);
            var users = new[]
            {
                new StaffUser { Username = "supervisor", DisplayName = "Parks Supervisor", Role = StaffRoles.Supervisor },
                new StaffUser { Username = "tech", DisplayName = "Field Technician", Role = StaffRoles.Staff, CrewId = facilities.Id },
            };
            foreach (var u in users)
            {
                u.PasswordHash = hasher.HashPassword(u, bootstrapPassword);
            }
            db.StaffUsers.AddRange(users);
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Bootstrapped staff accounts from Seed:StaffPassword. Rotate these credentials.");
        }
    }

    // Fictional city of Riverton. Polygons are [lat, lon] rings.
    private static IEnumerable<Park> SeedParks() =>
    [
        new Park
        {
            Name = "Riverside Park", District = "Downtown", AreaAcres = 52.4,
            Boundary = [new(40.0150, -105.2800), new(40.0150, -105.2700), new(40.0100, -105.2700), new(40.0100, -105.2800)]
        },
        new Park
        {
            Name = "Oak Hollow Playground", District = "Northside", AreaAcres = 6.1,
            Boundary = [new(40.0230, -105.2650), new(40.0230, -105.2600), new(40.0200, -105.2600), new(40.0200, -105.2650)]
        },
        new Park
        {
            Name = "Summit Trail Greenway", District = "Foothills", AreaAcres = 118.0,
            Boundary = [new(40.0320, -105.3000), new(40.0320, -105.2500), new(40.0300, -105.2500), new(40.0300, -105.3000)]
        },
        new Park
        {
            Name = "Civic Commons", District = "Downtown", AreaAcres = 9.8,
            // L-shaped to exercise the point-in-polygon logic.
            Boundary = [new(40.0080, -105.2750), new(40.0080, -105.2700), new(40.0065, -105.2700), new(40.0065, -105.2725), new(40.0050, -105.2725), new(40.0050, -105.2750)]
        },
    ];
}
