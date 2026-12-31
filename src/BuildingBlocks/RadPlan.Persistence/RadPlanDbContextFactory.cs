using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace RadPlan.Persistence;

/// <summary>
/// Design-time factory used by <c>dotnet ef</c> to generate migrations without booting the host.
/// The connection string is only a placeholder for model construction; it is not contacted.
/// </summary>
public sealed class RadPlanDbContextFactory : IDesignTimeDbContextFactory<RadPlanDbContext>
{
    public RadPlanDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("RADPLAN_DESIGN_CONNECTION")
            ?? "Host=localhost;Database=radplan_design;Username=radplan;Password=radplan";
        var options = new DbContextOptionsBuilder<RadPlanDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(typeof(RadPlanDbContext).Assembly.FullName))
            .Options;
        return new RadPlanDbContext(options);
    }
}
