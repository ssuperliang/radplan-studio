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

    public DbSet<UserRecord> Users => Set<UserRecord>();

    public DbSet<UserRoleRecord> UserRoles => Set<UserRoleRecord>();

    public DbSet<UserScopeRecord> UserScopes => Set<UserScopeRecord>();

    public DbSet<AuditEventRecord> AuditEvents => Set<AuditEventRecord>();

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

        modelBuilder.Entity<UserRecord>(entity =>
        {
            entity.ToTable("users", ModuleSchemas.Platform);
            entity.HasKey(user => user.UserId);
            entity.Property(user => user.UserId).HasColumnName("user_id");
            entity.Property(user => user.Issuer).HasColumnName("issuer").HasMaxLength(512).IsRequired();
            entity.Property(user => user.Subject).HasColumnName("subject").HasMaxLength(256).IsRequired();
            entity.Property(user => user.DisplayName).HasColumnName("display_name").HasMaxLength(256).IsRequired();
            entity.Property(user => user.IsActive).HasColumnName("is_active").IsRequired();
            entity.Property(user => user.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(user => user.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(user => user.LastSeenAt).HasColumnName("last_seen_at").IsRequired();
            entity.HasIndex(user => new { user.Issuer, user.Subject }).IsUnique();
            entity.HasMany(user => user.Roles)
                .WithOne(role => role.User)
                .HasForeignKey(role => role.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(user => user.Scopes)
                .WithOne(scope => scope.User)
                .HasForeignKey(scope => scope.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserRoleRecord>(entity =>
        {
            entity.ToTable("user_roles", ModuleSchemas.Platform);
            entity.HasKey(role => new { role.UserId, role.Role });
            entity.Property(role => role.UserId).HasColumnName("user_id");
            entity.Property(role => role.Role).HasColumnName("role").HasMaxLength(64).IsRequired();
        });

        modelBuilder.Entity<UserScopeRecord>(entity =>
        {
            entity.ToTable("user_scopes", ModuleSchemas.Platform);
            entity.HasKey(scope => new { scope.UserId, scope.ScopeType, scope.ScopeId, scope.Permission });
            entity.Property(scope => scope.UserId).HasColumnName("user_id");
            entity.Property(scope => scope.ScopeType).HasColumnName("scope_type").HasMaxLength(32).IsRequired();
            entity.Property(scope => scope.ScopeId).HasColumnName("scope_id").HasMaxLength(256).IsRequired();
            entity.Property(scope => scope.Permission).HasColumnName("permission").HasMaxLength(128).IsRequired();
            entity.Property(scope => scope.GrantedAt).HasColumnName("granted_at").IsRequired();
            entity.HasIndex(scope => new { scope.UserId, scope.Permission });
        });

        // Tamper-evident audit trail (T1.5.3): insert-only table owned by RadPlan.Audit. The
        // identity column allocates sequence numbers inside the append transaction; the append
        // path serializes writers with a database advisory lock so the digest chain stays linear.
        // The migration additionally installs a guard trigger rejecting UPDATE/DELETE at the
        // database level.
        modelBuilder.Entity<AuditEventRecord>(entity =>
        {
            entity.ToTable("audit_events", ModuleSchemas.Audit);
            entity.Property(record => record.Sequence).HasColumnName("sequence").ValueGeneratedOnAdd();
            entity.HasKey(record => record.Sequence);
            entity.Property(record => record.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(record => record.Timestamp).HasColumnName("timestamp").IsRequired();
            entity.Property(record => record.ActorIdentity).HasColumnName("actor_identity").HasMaxLength(768).IsRequired();
            entity.Property(record => record.ActorRole).HasColumnName("actor_role").HasMaxLength(64);
            entity.Property(record => record.Action).HasColumnName("action").HasMaxLength(128).IsRequired();
            entity.Property(record => record.TargetObjectId).HasColumnName("target_object_id").HasMaxLength(256);
            entity.Property(record => record.TargetRevision).HasColumnName("target_revision").HasMaxLength(256);
            entity.Property(record => record.Outcome).HasColumnName("outcome").HasMaxLength(64).IsRequired();
            entity.Property(record => record.Justification).HasColumnName("justification").HasMaxLength(512);
            entity.Property(record => record.CorrelationId).HasColumnName("correlation_id").HasMaxLength(128);
            entity.Property(record => record.TraceId).HasColumnName("trace_id").HasMaxLength(128);
            entity.Property(record => record.PayloadDigest).HasColumnName("payload_digest").HasMaxLength(64).IsFixedLength().IsRequired();
            entity.Property(record => record.PreviousEventDigest).HasColumnName("previous_event_digest").HasMaxLength(64).IsFixedLength();
            entity.Property(record => record.EventDigest).HasColumnName("event_digest").HasMaxLength(64).IsFixedLength().IsRequired();
            entity.HasIndex(record => record.Action);
            entity.HasIndex(record => record.Timestamp);
        });
    }
}
