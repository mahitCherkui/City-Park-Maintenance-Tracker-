using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ParkOps.Api.Data;

/// <summary>Lets <c>dotnet ef</c> build the model without booting the web host.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ParkOpsDbContext>
{
    public ParkOpsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ParkOpsDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
