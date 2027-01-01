using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using System.Text.Json;
using RadPlan.Contracts.Persistence;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;

namespace RadPlan.Persistence;

/// <summary>
/// Platform persistence context. Platform tables live in the <c>platform</c> schema; each clinical
/// module owns its own schema, provisioned by migrations and extended only by its owning module's
/// features. See docs/architecture/persistence.md.
/// </summary>
public sealed class RadPlanDbContext : DbContext
{
    private static readonly JsonSerializerOptions StagingJsonOptions = new(JsonSerializerDefaults.Web);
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

    // Canonical clinical graph (F2.1). Identity tables live in the patient schema; study/series
    // anchors in the imaging schema; cross-schema references are internal UUIDs validated by the
    // services, never database foreign keys (docs/architecture/persistence.md).
    public DbSet<PatientRecord> Patients => Set<PatientRecord>();

    public DbSet<PatientIdentifierRecord> PatientIdentifiers => Set<PatientIdentifierRecord>();

    public DbSet<PatientIdentityConflictRecord> PatientIdentityConflicts => Set<PatientIdentityConflictRecord>();

    public DbSet<CourseRecord> Courses => Set<CourseRecord>();

    public DbSet<StudyRecord> Studies => Set<StudyRecord>();

    public DbSet<SeriesRecord> Series => Set<SeriesRecord>();

    public DbSet<ClinicalObjectRecord> ClinicalObjects => Set<ClinicalObjectRecord>();

    public DbSet<ClinicalObjectReferenceRecord> ClinicalObjectReferences => Set<ClinicalObjectReferenceRecord>();

    public DbSet<ClinicalRevisionRecord> ClinicalRevisions => Set<ClinicalRevisionRecord>();

    public DbSet<RevisionProvenanceRecord> RevisionProvenance => Set<RevisionProvenanceRecord>();

    public DbSet<ClinicalDependencyRecord> ClinicalDependencies => Set<ClinicalDependencyRecord>();

    public DbSet<ClinicalEditLeaseRecord> ClinicalEditLeases => Set<ClinicalEditLeaseRecord>();

    // Staged import pipeline (F2.2 T2.2.4). Quarantine area in the imaging schema: batches and
    // per-instance staging rows ahead of any canonical clinical mutation.
    public DbSet<ImportBatchRecord> ImportBatches => Set<ImportBatchRecord>();

    public DbSet<StagedInstanceRecord> StagedInstances => Set<StagedInstanceRecord>();

    // Interoperability contracts (F2.3): machine-readable capability profiles per configured
    // source endpoint, recorded before transfers and enforced pre-flight (TPS-FR-144).
    public DbSet<ConnectorCapabilityProfileRecord> ConnectorCapabilityProfiles => Set<ConnectorCapabilityProfileRecord>();

    // Outbound transfer journal (F2.3 T2.3.4): destination/checksum/receipt/retry/reconciliation
    // evidence for clinical data exchanges (TPS-FR-146).
    public DbSet<OutboundTransferRecord> OutboundTransfers => Set<OutboundTransferRecord>();

    // Versioned UI navigation state (F2.4 T2.4.5, IF-15): presentation restoration only.
    // This table never stores or mutates clinical objects, revisions or approvals.
    public DbSet<WorkspaceSnapshotRecord> WorkspaceSnapshots => Set<WorkspaceSnapshotRecord>();

    public DbSet<WorkspaceCommandRecord> WorkspaceCommands => Set<WorkspaceCommandRecord>();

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

        ConfigureClinicalIdentity(modelBuilder);
        ConfigureClinicalObjectGraph(modelBuilder);
        ConfigureClinicalRevisions(modelBuilder);
        ConfigureClinicalDependencies(modelBuilder);
        ConfigureClinicalEditLeases(modelBuilder);
        ConfigureImportStaging(modelBuilder);
    }

    /// <summary>Patient/course identity and reconciliation tables (F2.1 T2.1.1, patient schema).</summary>
    private static void ConfigureClinicalIdentity(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PatientRecord>(entity =>
        {
            entity.ToTable("patients", ModuleSchemas.Patient);
            entity.HasKey(record => record.PatientId);
            entity.Property(record => record.PatientId).HasColumnName("patient_id");
            entity.Property(record => record.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.MergedIntoPatientId).HasColumnName("merged_into_patient_id");
            entity.Property(record => record.DisplayLabel).HasColumnName("display_label").HasMaxLength(256);
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<PatientIdentifierRecord>(entity =>
        {
            entity.ToTable("patient_identifiers", ModuleSchemas.Patient);
            entity.HasKey(record => record.IdentifierId);
            entity.Property(record => record.IdentifierId).HasColumnName("identifier_id");
            entity.Property(record => record.PatientId).HasColumnName("patient_id");
            entity.Property(record => record.Issuer).HasColumnName("issuer").HasMaxLength(512).IsRequired();
            entity.Property(record => record.Identifier).HasColumnName("identifier").HasMaxLength(256).IsRequired();
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            // Exactly one active binding (issuer, identifier) -> patient; collisions surface as
            // explicit conflict rows, never silent re-binding or merges.
            entity.HasIndex(record => new { record.Issuer, record.Identifier }).IsUnique();
            entity.HasOne<PatientRecord>()
                .WithMany()
                .HasForeignKey(record => record.PatientId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PatientIdentityConflictRecord>(entity =>
        {
            entity.ToTable("patient_identity_conflicts", ModuleSchemas.Patient);
            entity.HasKey(record => record.ConflictId);
            entity.Property(record => record.ConflictId).HasColumnName("conflict_id");
            entity.Property(record => record.Issuer).HasColumnName("issuer").HasMaxLength(512).IsRequired();
            entity.Property(record => record.Identifier).HasColumnName("identifier").HasMaxLength(256).IsRequired();
            entity.Property(record => record.ExistingPatientId).HasColumnName("existing_patient_id").IsRequired();
            entity.Property(record => record.IncomingPatientId).HasColumnName("incoming_patient_id");
            entity.Property(record => record.IncomingDetail).HasColumnName("incoming_detail").HasMaxLength(512);
            entity.Property(record => record.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.ResolvedPatientId).HasColumnName("resolved_patient_id");
            entity.Property(record => record.ResolvedBy).HasColumnName("resolved_by").HasMaxLength(768);
            entity.Property(record => record.ResolvedAt).HasColumnName("resolved_at");
            entity.Property(record => record.ResolutionNote).HasColumnName("resolution_note").HasMaxLength(512);
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => new { record.Issuer, record.Identifier, record.Status });
        });

        modelBuilder.Entity<CourseRecord>(entity =>
        {
            entity.ToTable("courses", ModuleSchemas.Patient);
            entity.HasKey(record => record.CourseId);
            entity.Property(record => record.CourseId).HasColumnName("course_id");
            entity.Property(record => record.PatientId).HasColumnName("patient_id");
            entity.Property(record => record.Label).HasColumnName("label").HasMaxLength(128).IsRequired();
            entity.Property(record => record.Intent).HasColumnName("intent").HasMaxLength(64);
            entity.Property(record => record.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => new { record.PatientId, record.Label }).IsUnique();
            entity.HasOne<PatientRecord>()
                .WithMany()
                .HasForeignKey(record => record.PatientId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Study/series anchors (imaging schema). patient_id references the patient schema as a
        // typed internal UUID without a database foreign key.
        modelBuilder.Entity<StudyRecord>(entity =>
        {
            entity.ToTable("studies", ModuleSchemas.Imaging);
            entity.HasKey(record => record.StudyId);
            entity.Property(record => record.StudyId).HasColumnName("study_id");
            entity.Property(record => record.PatientId).HasColumnName("patient_id");
            entity.Property(record => record.StudyInstanceUid).HasColumnName("study_instance_uid").HasMaxLength(64).IsRequired();
            entity.Property(record => record.StudyDate).HasColumnName("study_date");
            entity.Property(record => record.Description).HasColumnName("description").HasMaxLength(256);
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => record.StudyInstanceUid).IsUnique();
            entity.HasIndex(record => record.PatientId);
        });

        modelBuilder.Entity<SeriesRecord>(entity =>
        {
            entity.ToTable("series", ModuleSchemas.Imaging);
            entity.HasKey(record => record.SeriesId);
            entity.Property(record => record.SeriesId).HasColumnName("series_id");
            entity.Property(record => record.StudyId).HasColumnName("study_id");
            entity.Property(record => record.SeriesInstanceUid).HasColumnName("series_instance_uid").HasMaxLength(64).IsRequired();
            entity.Property(record => record.Modality).HasColumnName("modality").HasMaxLength(16).IsRequired();
            entity.Property(record => record.FrameOfReferenceUid).HasColumnName("frame_of_reference_uid").HasMaxLength(64);
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => record.SeriesInstanceUid).IsUnique();
            entity.HasIndex(record => record.StudyId);
            entity.HasOne<StudyRecord>()
                .WithMany()
                .HasForeignKey(record => record.StudyId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>Canonical clinical object/reference graph (F2.1 T2.1.2, patient schema, ADR-013).</summary>
    private static void ConfigureClinicalObjectGraph(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ClinicalObjectRecord>(entity =>
        {
            entity.ToTable("clinical_objects", ModuleSchemas.Patient);
            entity.HasKey(record => record.ObjectId);
            entity.Property(record => record.ObjectId).HasColumnName("object_id");
            entity.Property(record => record.PatientId).HasColumnName("patient_id");
            entity.Property(record => record.CourseId).HasColumnName("course_id");
            entity.Property(record => record.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.LogicalName).HasColumnName("logical_name").HasMaxLength(128);
            entity.Property(record => record.DicomUid).HasColumnName("dicom_uid").HasMaxLength(64);
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            // External DICOM UIDs are typed attributes unique per kind when present — never keys.
            entity.HasIndex(record => new { record.Kind, record.DicomUid }).IsUnique().HasFilter("dicom_uid IS NOT NULL");
            entity.HasIndex(record => record.PatientId);
            entity.HasOne<PatientRecord>()
                .WithMany()
                .HasForeignKey(record => record.PatientId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ClinicalObjectReferenceRecord>(entity =>
        {
            entity.ToTable("object_references", ModuleSchemas.Patient);
            entity.HasKey(record => record.ReferenceId);
            entity.Property(record => record.ReferenceId).HasColumnName("reference_id");
            entity.Property(record => record.SourceObjectId).HasColumnName("source_object_id");
            entity.Property(record => record.TargetObjectId).HasColumnName("target_object_id");
            entity.Property(record => record.RelationType).HasColumnName("relation_type").HasConversion<string>().HasMaxLength(64).IsRequired();
            entity.Property(record => record.Role).HasColumnName("role").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.ValidationState).HasColumnName("validation_state").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.CreatedByIdentity).HasColumnName("created_by_identity").HasMaxLength(768).IsRequired();
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => new { record.SourceObjectId, record.TargetObjectId, record.RelationType }).IsUnique();
            entity.HasIndex(record => record.TargetObjectId);
            entity.HasOne<ClinicalObjectRecord>()
                .WithMany()
                .HasForeignKey(record => record.SourceObjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>Immutable clinical revisions and provenance (F2.1 T2.1.3, patient schema, ADR-007).</summary>
    private static void ConfigureClinicalRevisions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ClinicalRevisionRecord>(entity =>
        {
            entity.ToTable("object_revisions", ModuleSchemas.Patient);
            entity.HasKey(record => record.RevisionId);
            entity.Property(record => record.RevisionId).HasColumnName("revision_id");
            entity.Property(record => record.ObjectId).HasColumnName("object_id");
            entity.Property(record => record.RevisionNo).HasColumnName("revision_no");
            entity.Property(record => record.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.ContentHash).HasColumnName("content_hash").HasMaxLength(64).IsFixedLength().IsRequired();
            entity.Property(record => record.ProvenanceManifestHash).HasColumnName("provenance_manifest_hash").HasMaxLength(64).IsFixedLength().IsRequired();
            entity.Property(record => record.RevisionToken).HasColumnName("revision_token").HasMaxLength(64).IsRequired();
            entity.Property(record => record.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128);
            entity.Property(record => record.CreatedByIdentity).HasColumnName("created_by_identity").HasMaxLength(768).IsRequired();
            entity.Property(record => record.ApprovedByIdentity).HasColumnName("approved_by_identity").HasMaxLength(768);
            entity.Property(record => record.ApprovedAt).HasColumnName("approved_at");
            entity.Property(record => record.ApprovalJustification).HasColumnName("approval_justification").HasMaxLength(512);
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => new { record.ObjectId, record.RevisionNo }).IsUnique();
            entity.HasIndex(record => new { record.ObjectId, record.Status });
            entity.HasIndex(record => record.IdempotencyKey).IsUnique().HasFilter("idempotency_key IS NOT NULL");
            entity.HasOne<ClinicalObjectRecord>()
                .WithMany()
                .HasForeignKey(record => record.ObjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RevisionProvenanceRecord>(entity =>
        {
            entity.ToTable("revision_provenance", ModuleSchemas.Patient);
            entity.HasKey(record => record.ProvenanceId);
            entity.Property(record => record.ProvenanceId).HasColumnName("provenance_id");
            entity.Property(record => record.RevisionId).HasColumnName("revision_id");
            entity.Property(record => record.ProvenanceNo).HasColumnName("provenance_no");
            entity.Property(record => record.EntryType).HasColumnName("entry_type").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.ExternalReference).HasColumnName("external_reference").HasMaxLength(256);
            entity.Property(record => record.ReferencedRevisionId).HasColumnName("referenced_revision_id");
            entity.Property(record => record.ArtifactSha256).HasColumnName("artifact_sha256").HasMaxLength(64).IsFixedLength();
            entity.Property(record => record.Detail).HasColumnName("detail").HasMaxLength(256);
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.HasIndex(record => record.RevisionId);
            entity.HasOne<ClinicalRevisionRecord>()
                .WithMany()
                .HasForeignKey(record => record.RevisionId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>Dependency tracking and stale-result invalidation (F2.1 T2.1.4, patient schema, ADR-007).</summary>
    private static void ConfigureClinicalDependencies(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ClinicalDependencyRecord>(entity =>
        {
            entity.ToTable("object_dependencies", ModuleSchemas.Patient);
            entity.HasKey(record => record.DependencyId);
            entity.Property(record => record.DependencyId).HasColumnName("dependency_id");
            entity.Property(record => record.DependentRevisionId).HasColumnName("dependent_revision_id");
            entity.Property(record => record.UpstreamObjectId).HasColumnName("upstream_object_id");
            entity.Property(record => record.UpstreamRevisionId).HasColumnName("upstream_revision_id");
            entity.Property(record => record.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.ExpectedContentHash).HasColumnName("expected_content_hash").HasMaxLength(64).IsFixedLength().IsRequired();
            entity.Property(record => record.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.StaleReason).HasColumnName("stale_reason").HasConversion<string>().HasMaxLength(32);
            entity.Property(record => record.InvalidatedAt).HasColumnName("invalidated_at");
            entity.Property(record => record.InvalidatedByRevisionId).HasColumnName("invalidated_by_revision_id");
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => new { record.DependentRevisionId, record.Kind, record.UpstreamObjectId }).IsUnique();
            entity.HasIndex(record => new { record.UpstreamObjectId, record.Status });
            entity.HasIndex(record => record.UpstreamRevisionId);
            entity.HasOne<ClinicalRevisionRecord>()
                .WithMany()
                .HasForeignKey(record => record.DependentRevisionId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>Renewable edit leases over clinical objects (F2.1 T2.1.5, patient schema, ADR-007).</summary>
    private static void ConfigureClinicalEditLeases(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ClinicalEditLeaseRecord>(entity =>
        {
            entity.ToTable("object_edit_leases", ModuleSchemas.Patient);
            entity.HasKey(record => record.LeaseId);
            entity.Property(record => record.LeaseId).HasColumnName("lease_id");
            entity.Property(record => record.ObjectId).HasColumnName("object_id");
            entity.Property(record => record.HolderIdentity).HasColumnName("holder_identity").HasMaxLength(768).IsRequired();
            entity.Property(record => record.AcquiredAt).HasColumnName("acquired_at").IsRequired();
            entity.Property(record => record.ExpiresAt).HasColumnName("expires_at").IsRequired();
            entity.Property(record => record.RenewCount).HasColumnName("renew_count").IsRequired();
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            // Exactly one lease row per object: the unique index is the mutual-exclusion fallback
            // when two acquirers race past the empty check (the service surfaces the winner).
            entity.HasIndex(record => record.ObjectId).IsUnique();
            entity.HasOne<ClinicalObjectRecord>()
                .WithMany()
                .HasForeignKey(record => record.ObjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>Staged import quarantine area (F2.2 T2.2.4, imaging schema).</summary>
    private static void ConfigureImportStaging(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportBatchRecord>(entity =>
        {
            entity.ToTable("import_batches", ModuleSchemas.Imaging);
            entity.HasKey(record => record.BatchId);
            entity.Property(record => record.BatchId).HasColumnName("batch_id");
            entity.Property(record => record.SourceKind).HasColumnName("source_kind").HasMaxLength(32).IsRequired();
            entity.Property(record => record.SourceLabel).HasColumnName("source_label").HasMaxLength(256);
            entity.Property(record => record.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.PublishIdempotencyKey).HasColumnName("publish_idempotency_key").HasMaxLength(128);
            entity.Property(record => record.PublishedAt).HasColumnName("published_at");
            entity.Property(record => record.CreatedByIdentity).HasColumnName("created_by_identity").HasMaxLength(768).IsRequired();
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => record.PublishIdempotencyKey).IsUnique().HasFilter("publish_idempotency_key IS NOT NULL");
            entity.HasIndex(record => record.Status);
            entity.HasMany(record => record.Instances)
                .WithOne()
                .HasForeignKey(instance => instance.BatchId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StagedInstanceRecord>(entity =>
        {
            entity.ToTable("staged_instances", ModuleSchemas.Imaging);
            entity.HasKey(record => record.StagedInstanceId);
            entity.Property(record => record.StagedInstanceId).HasColumnName("staged_instance_id");
            entity.Property(record => record.BatchId).HasColumnName("batch_id");
            entity.Property(record => record.SourceKind).HasColumnName("source_kind").HasMaxLength(32).IsRequired();
            entity.Property(record => record.SourceLocation).HasColumnName("source_location").HasMaxLength(512);
            entity.Property(record => record.StudyInstanceUid).HasColumnName("study_instance_uid").HasMaxLength(64);
            entity.Property(record => record.SeriesInstanceUid).HasColumnName("series_instance_uid").HasMaxLength(64);
            entity.Property(record => record.SopInstanceUid).HasColumnName("sop_instance_uid").HasMaxLength(64);
            entity.Property(record => record.SopClassUid).HasColumnName("sop_class_uid").HasMaxLength(64);
            entity.Property(record => record.Modality).HasColumnName("modality").HasMaxLength(16);
            entity.Property(record => record.TransferSyntaxUid).HasColumnName("transfer_syntax_uid").HasMaxLength(64);
            entity.Property(record => record.FrameOfReferenceUid).HasColumnName("frame_of_reference_uid").HasMaxLength(64);
            entity.Property(record => record.PatientIdentifier).HasColumnName("patient_identifier").HasMaxLength(64).IsRequired();
            entity.Property(record => record.PatientIdentifierIssuer).HasColumnName("patient_identifier_issuer").HasMaxLength(64).IsRequired(false).HasDefaultValue(string.Empty);
            entity.Property(record => record.PatientName).HasColumnName("patient_name").HasMaxLength(192);
            entity.Property(record => record.PatientBirthDate).HasColumnName("patient_birth_date").HasMaxLength(32);
            entity.Property(record => record.PatientSex).HasColumnName("patient_sex").HasMaxLength(8);
            entity.Property(record => record.InstanceNumber).HasColumnName("instance_number").HasMaxLength(32);
            entity.Property(record => record.ReferencedSopInstanceUids).HasColumnName("referenced_sop_instance_uids");
            entity.Property(record => record.ByteLength).HasColumnName("byte_length").IsRequired();
            entity.Property(record => record.ChecksumSha256).HasColumnName("checksum_sha256").HasMaxLength(64).IsFixedLength().IsRequired();
            entity.Property(record => record.ObjectState).HasColumnName("object_state").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.MatchedPatientId).HasColumnName("matched_patient_id");
            entity.Property(record => record.Diagnostics)
                .HasColumnName("diagnostics")
                .HasConversion(
                    diagnostics => JsonSerializer.Serialize(diagnostics, StagingJsonOptions),
                    json => string.IsNullOrWhiteSpace(json)
                        ? new List<StagedDiagnostic>()
                        : JsonSerializer.Deserialize<List<StagedDiagnostic>>(json, StagingJsonOptions) ?? new List<StagedDiagnostic>(),
                    new ValueComparer<List<StagedDiagnostic>>(
                        (left, right) => left!.SequenceEqual(right!),
                        diagnostics => diagnostics.Aggregate(0, (hash, diagnostic) => hash ^ diagnostic.GetHashCode()),
                        diagnostics => diagnostics.ToList()));
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            // An exact re-submit (same UID, same content) inside one batch dedupes; a UID
            // collision (same UID, differing bytes) is allowed to exist as its own flagged row.
            entity.HasIndex(record => new { record.BatchId, record.SopInstanceUid, record.ChecksumSha256 }).IsUnique()
                .HasFilter("sop_instance_uid IS NOT NULL");
            entity.HasIndex(record => new { record.BatchId, record.ObjectState });
            entity.HasIndex(record => record.SopInstanceUid);
        });

        // Interoperability capability profiles (F2.3 T2.3.3). One row per configured source
        // endpoint; list-valued fields serialise as JSON (same pattern as staging diagnostics).
        modelBuilder.Entity<ConnectorCapabilityProfileRecord>(entity =>
        {
            entity.ToTable("connector_capability_profiles", ModuleSchemas.Imaging);
            entity.HasKey(record => record.ProfileId);
            entity.Property(record => record.ProfileId).HasColumnName("profile_id");
            entity.Property(record => record.SourceKind).HasColumnName("source_kind").HasMaxLength(32).IsRequired();
            entity.Property(record => record.SourceLabel).HasColumnName("source_label").HasMaxLength(256).IsRequired();
            entity.Property(record => record.SdkVersion).HasColumnName("sdk_version").HasMaxLength(32).IsRequired();
            entity.Property(record => record.AdapterName).HasColumnName("adapter_name").HasMaxLength(128).IsRequired();
            entity.Property(record => record.AdapterVersion).HasColumnName("adapter_version").HasMaxLength(32).IsRequired();
            entity.Property(record => record.SupportsQuery).HasColumnName("supports_query").IsRequired();
            entity.Property(record => record.SupportsRetrieve).HasColumnName("supports_retrieve").IsRequired();
            entity.Property(record => record.SupportsStore).HasColumnName("supports_store").IsRequired();
            entity.Property(record => record.SupportsPush).HasColumnName("supports_push").IsRequired();
            entity.Property(record => record.SupportedSopClasses)
                .HasColumnName("supported_sop_classes")
                .HasConversion(
                    values => JsonSerializer.Serialize(values, StagingJsonOptions),
                    json => string.IsNullOrWhiteSpace(json)
                        ? new List<string>()
                        : JsonSerializer.Deserialize<List<string>>(json, StagingJsonOptions) ?? new List<string>(),
                    new ValueComparer<List<string>>(
                        (left, right) => left!.SequenceEqual(right!),
                        values => values.Aggregate(0, (hash, value) => hash ^ value.GetHashCode()),
                        values => values.ToList()));
            entity.Property(record => record.SupportedTransferSyntaxes)
                .HasColumnName("supported_transfer_syntaxes")
                .HasConversion(
                    values => JsonSerializer.Serialize(values, StagingJsonOptions),
                    json => string.IsNullOrWhiteSpace(json)
                        ? new List<string>()
                        : JsonSerializer.Deserialize<List<string>>(json, StagingJsonOptions) ?? new List<string>(),
                    new ValueComparer<List<string>>(
                        (left, right) => left!.SequenceEqual(right!),
                        values => values.Aggregate(0, (hash, value) => hash ^ value.GetHashCode()),
                        values => values.ToList()));
            entity.Property(record => record.Protocols)
                .HasColumnName("protocols")
                .HasConversion(
                    values => JsonSerializer.Serialize(values, StagingJsonOptions),
                    json => string.IsNullOrWhiteSpace(json)
                        ? new List<string>()
                        : JsonSerializer.Deserialize<List<string>>(json, StagingJsonOptions) ?? new List<string>(),
                    new ValueComparer<List<string>>(
                        (left, right) => left!.SequenceEqual(right!),
                        values => values.Aggregate(0, (hash, value) => hash ^ value.GetHashCode()),
                        values => values.ToList()));
            entity.Property(record => record.Pinned).HasColumnName("pinned").IsRequired();
            entity.Property(record => record.RecordedByIdentity).HasColumnName("recorded_by_identity").HasMaxLength(768).IsRequired();
            entity.Property(record => record.RecordedAt).HasColumnName("recorded_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => new { record.SourceKind, record.SourceLabel }).IsUnique();
            entity.HasIndex(record => record.UpdatedAt);
        });

        // Outbound transfer journal (F2.3 T2.3.4). Unique idempotency per destination; the state
        // machine is additionally guarded by a DB CHECK so no path can persist an unknown state.
        modelBuilder.Entity<OutboundTransferRecord>(entity =>
        {
            entity.ToTable("outbound_transfers", ModuleSchemas.Imaging, table =>
                table.HasCheckConstraint(
                    "ck_outbound_transfers_state",
                    "state IN ('Pending','InFlight','Delivered','Failed','NeedsReconciliation')"));
            entity.HasKey(record => record.TransferId);
            entity.Property(record => record.TransferId).HasColumnName("transfer_id");
            entity.Property(record => record.DestinationKind).HasColumnName("destination_kind").HasMaxLength(32).IsRequired();
            entity.Property(record => record.DestinationLabel).HasColumnName("destination_label").HasMaxLength(256).IsRequired();
            entity.Property(record => record.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128).IsRequired();
            entity.Property(record => record.PayloadRefs)
                .HasColumnName("payload_refs")
                .HasConversion(
                    refs => JsonSerializer.Serialize(refs, OutboundTransferJson.Options),
                    json => string.IsNullOrWhiteSpace(json)
                        ? new List<OutboundPayloadRef>()
                        : JsonSerializer.Deserialize<List<OutboundPayloadRef>>(json, OutboundTransferJson.Options) ?? new List<OutboundPayloadRef>(),
                    new ValueComparer<List<OutboundPayloadRef>>(
                        (left, right) => left!.SequenceEqual(right!),
                        refs => refs.Aggregate(0, (hash, reference) => hash ^ reference.GetHashCode()),
                        refs => refs.ToList()));
            entity.Property(record => record.StagedBatchId).HasColumnName("staged_batch_id");
            entity.Property(record => record.State).HasColumnName("state").HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(record => record.AttemptCount).HasColumnName("attempt_count").IsRequired();
            entity.Property(record => record.MaxAttempts).HasColumnName("max_attempts").IsRequired();
            entity.Property(record => record.Receipt)
                .HasColumnName("receipt")
                .HasConversion(
                    receipt => receipt == null ? null : JsonSerializer.Serialize(receipt, OutboundTransferJson.Options),
                    json => string.IsNullOrWhiteSpace(json)
                        ? null
                        : JsonSerializer.Deserialize<OutboundReceipt>(json, OutboundTransferJson.Options),
                    new ValueComparer<OutboundReceipt?>(
                        (left, right) => JsonSerializer.Serialize(left, OutboundTransferJson.Options) == JsonSerializer.Serialize(right, OutboundTransferJson.Options),
                        receipt => receipt == null ? 0 : JsonSerializer.Serialize(receipt, OutboundTransferJson.Options).GetHashCode(),
                        receipt => receipt == null ? null : JsonSerializer.Deserialize<OutboundReceipt>(JsonSerializer.Serialize(receipt, OutboundTransferJson.Options), OutboundTransferJson.Options)));
            entity.Property(record => record.LastErrorCode).HasColumnName("last_error_code").HasMaxLength(64);
            entity.Property(record => record.LastErrorMessage).HasColumnName("last_error_message").HasMaxLength(1024);
            entity.Property(record => record.LastAttemptAt).HasColumnName("last_attempt_at");
            entity.Property(record => record.DeliveredAt).HasColumnName("delivered_at");
            entity.Property(record => record.CreatedByIdentity).HasColumnName("created_by_identity").HasMaxLength(768).IsRequired();
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => new { record.DestinationKind, record.DestinationLabel, record.IdempotencyKey }).IsUnique();
            entity.HasIndex(record => record.State);
            entity.HasIndex(record => record.UpdatedAt);
        });

        modelBuilder.Entity<WorkspaceSnapshotRecord>(entity =>
        {
            entity.ToTable("workspace_snapshots", ModuleSchemas.Workspace);
            entity.HasKey(record => record.WorkspaceId);
            entity.Property(record => record.WorkspaceId).HasColumnName("workspace_id");
            entity.Property(record => record.OwnerSubject).HasColumnName("owner_subject").HasMaxLength(768).IsRequired();
            entity.Property(record => record.PatientId).HasColumnName("patient_id");
            entity.Property(record => record.StateSchemaVersion).HasColumnName("state_schema_version").HasMaxLength(16).IsRequired().HasDefaultValue(WorkspaceSnapshotSchema.CurrentStateSchemaVersion);
            entity.Property(record => record.ContextKind).HasColumnName("context_kind").HasMaxLength(16).IsRequired().HasDefaultValue(WorkspaceSnapshotSchema.ContextKindPatient);
            entity.Property(record => record.CourseId).HasColumnName("course_id");
            entity.Property(record => record.SnapshotVersion).HasColumnName("snapshot_version").IsRequired();
            entity.Property(record => record.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128);
            entity.Property(record => record.StateFingerprint).HasColumnName("state_fingerprint").HasMaxLength(64).IsRequired();
            entity.Property(record => record.StateJson).HasColumnName("state_json").IsRequired();
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.HasIndex(record => new { record.OwnerSubject, record.PatientId })
                .IsUnique()
                .HasDatabaseName("ux_workspace_snapshots_owner_patient")
                .HasFilter("context_kind = 'patient'");
            entity.HasIndex(record => new { record.OwnerSubject, record.CourseId })
                .IsUnique()
                .HasDatabaseName("ux_workspace_snapshots_owner_course")
                .HasFilter("context_kind = 'course'");
            entity.HasIndex(record => new { record.OwnerSubject, record.UpdatedAt });
        });

        modelBuilder.Entity<WorkspaceCommandRecord>(entity =>
        {
            entity.ToTable("command_journal", ModuleSchemas.Workspace);
            entity.HasKey(record => record.CommandId);
            entity.Property(record => record.CommandId).HasColumnName("command_id");
            entity.Property(record => record.OwnerSubject).HasColumnName("owner_subject").HasMaxLength(768).IsRequired();
            entity.Property(record => record.ActorIdentity).HasColumnName("actor_identity").HasMaxLength(768).IsRequired();
            entity.Property(record => record.PatientId).HasColumnName("patient_id");
            entity.Property(record => record.ObjectId).HasColumnName("object_id");
            entity.Property(record => record.TargetRevisionId).HasColumnName("target_revision_id");
            entity.Property(record => record.CommandKind).HasColumnName("command_kind").HasMaxLength(32).IsRequired();
            entity.Property(record => record.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128).IsRequired();
            entity.Property(record => record.RequestFingerprint).HasColumnName("request_fingerprint").HasMaxLength(64).IsRequired();
            entity.Property(record => record.ExpectedRevisionToken).HasColumnName("expected_revision_token").HasMaxLength(128);
            entity.Property(record => record.ContentHash).HasColumnName("content_hash").HasMaxLength(64).IsRequired();
            entity.Property(record => record.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
            entity.Property(record => record.ResultingRevisionId).HasColumnName("resulting_revision_id");
            entity.Property(record => record.ResultingRevisionToken).HasColumnName("resulting_revision_token").HasMaxLength(128).IsRequired();
            entity.Property(record => record.ResultingRevisionNo).HasColumnName("resulting_revision_no");
            entity.Property(record => record.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(record => record.CommittedAt).HasColumnName("committed_at").IsRequired();
            entity.HasIndex(record => new { record.OwnerSubject, record.IdempotencyKey }).IsUnique().HasDatabaseName("ux_command_journal_owner_key");
            entity.HasIndex(record => new { record.OwnerSubject, record.PatientId, record.CommittedAt }).HasDatabaseName("ix_command_journal_owner_patient_time");
            entity.HasIndex(record => new { record.PatientId, record.ObjectId }).HasDatabaseName("ix_command_journal_patient_object");
        });
    }
}