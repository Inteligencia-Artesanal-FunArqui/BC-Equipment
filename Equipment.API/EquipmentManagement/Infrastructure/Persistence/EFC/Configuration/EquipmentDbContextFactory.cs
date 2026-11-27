using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace OsitoPolar.EquipmentService.Infrastructure.Persistence.EFC.Configuration;

/// <summary>Used only by "dotnet ef" (no DB connection is made to scaffold migrations).</summary>
public class EquipmentDbContextFactory : IDesignTimeDbContextFactory<EquipmentDbContext>
{
    public EquipmentDbContext CreateDbContext(string[] args)
    {
        var conn = Environment.GetEnvironmentVariable("DESIGN_TIME_CONNECTION")
                   ?? "Server=localhost;Database=design;User=design;Password=design";
        var b = new DbContextOptionsBuilder<EquipmentDbContext>();
        b.UseMySQL(conn);
        return new EquipmentDbContext(b.Options);
    }
}
