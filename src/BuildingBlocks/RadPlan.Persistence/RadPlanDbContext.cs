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

    public DbSet<ArtifactRecord> Artifacts => Set<ArtifactRecord>();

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

        modelBuilder.Entity<ArtifactRecord>(entity =>
        {
            entity.ToTable("artifacts", ModuleSchemas.Platform);
            entity.HasKey(record => record.Sha256);
            entity.Property(record => record.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength().IsRequired();
            entity.Property(record => record.ByteLength).HasColumnName("byte_length").IsRequired();
            entity.Property(record => record.MediaType).HasColumnName("media_type").HasMaxLength(128).IsRequired();
            entity.Property(record => record.StorageKey).HasColumnName("storage_key").HasMaxLength(512).IsRequired();
            entity.Property(record => record.State).HasColumnName("state").HasMaxLength(32).IsRequired();
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.HasIndex(record => record.State);
        });
    }
}
