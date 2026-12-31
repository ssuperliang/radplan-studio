using Microsoft.EntityFrameworkCore;
using RadPlan.Contracts.Persistence;

namespace RadPlan.Persistence;

/// <summary>
/// Platform persistence context. Platform tables live in the <c>platform</c> schema; each clinical
/// module owns its own schema, provisioned by migrations and extended only by its owning module's
/// features. See docs/architecture/persistence.md.
/// </summary>
public sealed class RadPlanDbContext : DbContext
{
    public RadPlanDbContext(DbContextOptions<RadPlanDbContext> options)
        : base(options)
    {
    }

    public DbSet<SchemaVersionRecord> SchemaVersions => Set<SchemaVersionRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(ModuleSchemas.Platform);

        modelBuilder.Entity<SchemaVersionRecord>(entity =>
        {
            entity.ToTable("schema_versions", ModuleSchemas.Platform);
            entity.HasKey(record => record.Schema);
            entity.Property(record => record.Schema).HasColumnName("schema").HasMaxLength(64).IsRequired();
            entity.Property(record => record.Version).HasColumnName("version").HasMaxLength(32).IsRequired();
            entity.Property(record => record.Migration).HasColumnName("migration").HasMaxLength(256).IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });
    }
}
