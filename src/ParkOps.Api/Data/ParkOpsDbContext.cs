using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using ParkOps.Api.Domain;

namespace ParkOps.Api.Data;

public class ParkOpsDbContext(DbContextOptions<ParkOpsDbContext> options) : DbContext(options)
{
    public DbSet<Park> Parks => Set<Park>();
    public DbSet<Crew> Crews => Set<Crew>();
    public DbSet<ServiceRequest> ServiceRequests => Set<ServiceRequest>();
    public DbSet<RequestEvent> RequestEvents => Set<RequestEvent>();
    public DbSet<StaffUser> StaffUsers => Set<StaffUser>();
    public DbSet<MaintenanceSchedule> MaintenanceSchedules => Set<MaintenanceSchedule>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<RequestSubscriber> RequestSubscribers => Set<RequestSubscriber>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite has no timezone-aware type; store UTC and mark values as UTC when read back.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue ? v.Value.ToUniversalTime() : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Park>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(120).IsRequired();
            e.Property(p => p.District).HasMaxLength(80);
            e.HasIndex(p => p.Name).IsUnique();
        });

        b.Entity<Crew>(e =>
        {
            e.Property(c => c.Name).HasMaxLength(80).IsRequired();
            e.Property(c => c.SkillsCsv).HasMaxLength(400);
        });

        b.Entity<ServiceRequest>(e =>
        {
            e.Property(r => r.TrackingCode).HasMaxLength(16).IsRequired();
            e.HasIndex(r => r.TrackingCode).IsUnique();
            e.Property(r => r.Description).HasMaxLength(2000).IsRequired();
            e.Property(r => r.ReporterContact).HasMaxLength(200);
            e.Property(r => r.ResolutionNotes).HasMaxLength(2000);
            e.Property(r => r.Category).HasConversion<string>().HasMaxLength(32);
            e.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(r => r.Source).HasConversion<string>().HasMaxLength(16).HasDefaultValue(RequestSource.Resident);
            e.HasOne<MaintenanceSchedule>().WithMany().HasForeignKey(r => r.MaintenanceScheduleId).OnDelete(DeleteBehavior.SetNull);
            e.Property(r => r.ConcurrencyStamp).IsConcurrencyToken();
            e.Ignore(r => r.Location);
            e.Ignore(r => r.IsOpen);

            // Hot query paths: staff queue filtering, duplicate detection, SLA scanning.
            e.HasIndex(r => new { r.Status, r.PriorityScore });
            e.HasIndex(r => new { r.Category, r.Status, r.Latitude, r.Longitude });
            e.HasIndex(r => new { r.Status, r.SlaDueAtUtc });
            e.HasIndex(r => r.AssignedCrewId);

            e.HasOne(r => r.Park).WithMany().HasForeignKey(r => r.ParkId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(r => r.AssignedCrew).WithMany().HasForeignKey(r => r.AssignedCrewId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(r => r.Asset).WithMany().HasForeignKey(r => r.AssetId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(r => new { r.AssetId, r.CreatedAtUtc }); // failure history
            e.HasOne(r => r.DuplicateOf).WithMany().HasForeignKey(r => r.DuplicateOfId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(r => r.Events).WithOne().HasForeignKey(ev => ev.ServiceRequestId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<RequestEvent>(e =>
        {
            e.Property(ev => ev.Type).HasMaxLength(40).IsRequired();
            e.Property(ev => ev.Actor).HasMaxLength(80).IsRequired();
            e.Property(ev => ev.Note).HasMaxLength(2000);
            e.Property(ev => ev.FromStatus).HasConversion<string>().HasMaxLength(16);
            e.Property(ev => ev.ToStatus).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(ev => new { ev.ServiceRequestId, ev.AtUtc });
        });

        b.Entity<MaintenanceSchedule>(e =>
        {
            e.Property(m => m.Title).HasMaxLength(120).IsRequired();
            e.Property(m => m.Instructions).HasMaxLength(2000);
            e.Property(m => m.Category).HasConversion<string>().HasMaxLength(32);
            e.HasOne(m => m.Park).WithMany().HasForeignKey(m => m.ParkId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(m => new { m.Active, m.NextDueUtc });
        });

        b.Entity<Asset>(e =>
        {
            e.Property(a => a.Kind).HasConversion<string>().HasMaxLength(24);
            e.Property(a => a.Tag).HasMaxLength(24).IsRequired();
            e.Property(a => a.Name).HasMaxLength(120).IsRequired();
            e.Property(a => a.Notes).HasMaxLength(1000);
            e.HasIndex(a => a.Tag).IsUnique();
            e.HasIndex(a => new { a.Active, a.Kind, a.Latitude }); // auto-link bounding-box query
            e.HasOne(a => a.Park).WithMany().HasForeignKey(a => a.ParkId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(a => a.Location);
        });

        b.Entity<Notification>(e =>
        {
            e.Property(n => n.Channel).HasConversion<string>().HasMaxLength(8);
            e.Property(n => n.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(n => n.Recipient).HasMaxLength(200).IsRequired();
            e.Property(n => n.Template).HasMaxLength(40).IsRequired();
            e.Property(n => n.PayloadJson).HasMaxLength(4000).IsRequired();
            e.Property(n => n.ProviderMessageId).HasMaxLength(200);
            e.Property(n => n.LastError).HasMaxLength(1000);
            e.HasOne<ServiceRequest>().WithMany().HasForeignKey(n => n.ServiceRequestId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(n => new { n.Status, n.NextAttemptAtUtc }); // claim query
        });

        b.Entity<RequestSubscriber>(e =>
        {
            e.Property(s => s.Channel).HasConversion<string>().HasMaxLength(8);
            e.Property(s => s.Recipient).HasMaxLength(200).IsRequired();
            e.HasOne<ServiceRequest>().WithMany().HasForeignKey(s => s.ServiceRequestId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => new { s.ServiceRequestId, s.Recipient }).IsUnique();
        });

        b.Entity<StaffUser>(e =>
        {
            e.Property(u => u.Username).HasMaxLength(60).IsRequired();
            e.HasIndex(u => u.Username).IsUnique();
            e.Property(u => u.Role).HasMaxLength(20).IsRequired();
            e.HasOne(u => u.Crew).WithMany().HasForeignKey(u => u.CrewId).OnDelete(DeleteBehavior.SetNull);
        });
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        foreach (var entry in ChangeTracker.Entries<ServiceRequest>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.CreatedAtUtc == default) entry.Entity.CreatedAtUtc = now;
                entry.Entity.UpdatedAtUtc = now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAtUtc = now;
                entry.Entity.ConcurrencyStamp = Guid.NewGuid();
            }
        }
        return base.SaveChangesAsync(cancellationToken);
    }
}
