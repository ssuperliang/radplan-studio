namespace RadPlan.Contracts.Audit;

/// <summary>
/// Canonical audit-trail event taxonomy (T1.5.3). Action slugs are contract values: never rename
/// or reuse one; new event sources add new slugs and document them in
/// docs/architecture/clinical-audit.md. Action slugs use lowercase dotted namespace form and carry
/// no patient identifiers — event targets are opaque stable IDs.
/// </summary>
public static class AuditActions
{
    /// <summary>Token authentication challenge failed (invalid/expired credential).</summary>
    public const string AuthChallengeFailed = "auth.challenge_failed";

    /// <summary>Authenticated request was denied by authorization (insufficient permission/scope).</summary>
    public const string AuthForbidden = "auth.forbidden";

    /// <summary>Authenticated identity was provisioned for the first time (JIT user creation).</summary>
    public const string UserProvisioned = "user.provisioned";

    /// <summary>Provisioned identity was updated from token claims (display name or roles changed).</summary>
    public const string UserUpdated = "user.updated";

    /// <summary>Content-addressed artifact was published (recorded with the artifact digest).</summary>
    public const string ArtifactPublished = "artifact.published";

    /// <summary>Stored artifact bytes failed integrity verification and were quarantined.</summary>
    public const string ArtifactQuarantined = "artifact.quarantined";

    /// <summary>A principal read paged audit events; access to the trail is itself audited.</summary>
    public const string AuditRead = "audit.read";

    /// <summary>A principal ran audit-chain verification; the outcome is recorded.</summary>
    public const string AuditVerify = "audit.verify";

    /// <summary>The host applied and validated its effective configuration at startup (fingerprint only, no secret values).</summary>
    public const string SystemConfigurationApplied = "system.configuration_applied";

    /// <summary>A principal read the operations diagnostics snapshot; access to diagnostics is itself audited.</summary>
    public const string DiagnosticsRead = "diagnostics.read";

    /// <summary>Draft revision content was replaced under a matching If-Match revision token (F2.1 T2.1.5).</summary>
    public const string ClinicalRevisionContentUpdated = "clinical.revision_content_updated";

    /// <summary>An optimistic-concurrency write was refused by revision-token mismatch (F2.1 T2.1.5).</summary>
    public const string ClinicalRevisionConflictDenied = "clinical.revision_conflict_denied";

    /// <summary>A clinical revision was approved; downstream invalidation followed in the same request (F2.1 T2.1.5).</summary>
    public const string ClinicalRevisionApproved = "clinical.revision_approved";

    /// <summary>An edit lease was acquired or renewed for a clinical object (F2.1 T2.1.5).</summary>
    public const string ClinicalEditLeaseAcquired = "clinical.edit_lease_acquired";

    /// <summary>An edit lease was released by its holder (F2.1 T2.1.5).</summary>
    public const string ClinicalEditLeaseReleased = "clinical.edit_lease_released";

    /// <summary>A write was refused because another actor holds an active edit lease (F2.1 T2.1.5).</summary>
    public const string ClinicalEditLeaseDenied = "clinical.edit_lease_denied";

    /// <summary>A historical plan revision was migrated into a new draft revision; the manifest records conversions and unsupported features (F2.1 T2.1.6).</summary>
    public const string ClinicalPlanMigrationRecorded = "clinical.plan_migration_recorded";

    /// <summary>An operator ran the idempotent stale-state reconciliation sweep (review fix F7).</summary>
    public const string ClinicalStaleStateReconciled = "clinical.stale_state_reconciled";

    /// <summary>DICOM instances were staged into an import batch (F2.2 T2.2.4; target is the batch id).</summary>
    public const string ImportStaged = "import.staged";

    /// <summary>A staged import batch was resolved (identity + reference evaluation, F2.2 T2.2.4).</summary>
    public const string ImportResolutionRun = "import.resolution_run";

    /// <summary>A staged import batch was published into the canonical graph atomically (F2.2 T2.2.4).</summary>
    public const string ImportPublished = "import.published";

    /// <summary>A staged import publish was refused because flagged instances remain non-releasable (F2.2 T2.2.4 red line).</summary>
    public const string ImportPublishRefused = "import.publish_refused";

    /// <summary>An interoperability capability profile was recorded/refreshed from connector declarations (F2.3 T2.3.3).</summary>
    public const string InteropProfileRefreshed = "interop.profile_refreshed";

    /// <summary>An interoperability capability pre-flight refused a transfer before it started (F2.3 T2.3.3).</summary>
    public const string InteropCapabilityRefused = "interop.capability_refused";

    /// <summary>An outbound transfer journal entry was recorded (F2.3 T2.3.4, TPS-FR-146).</summary>
    public const string OutboundTransferRecorded = "interop.outbound_recorded";

    /// <summary>An outbound transfer attempt was started after server-side checksum verification (F2.3 T2.3.4).</summary>
    public const string OutboundAttemptStarted = "interop.outbound_attempt_started";

    /// <summary>An outbound transfer was marked delivered from a matching destination receipt (F2.3 T2.3.4, TPS-FR-142).</summary>
    public const string OutboundDelivered = "interop.outbound_delivered";

    /// <summary>An outbound transfer attempt failed with typed diagnostics (F2.3 T2.3.4).</summary>
    public const string OutboundFailed = "interop.outbound_failed";

    /// <summary>An operator re-queued a failed outbound transfer within its bounded attempts (F2.3 T2.3.4).</summary>
    public const string OutboundRetried = "interop.outbound_retried";

    /// <summary>A delivered/in-flight outbound transfer was flagged for reconciliation (F2.3 T2.3.4).</summary>
    public const string OutboundReconciliationFlagged = "interop.outbound_reconciliation_flagged";

    /// <summary>A durable workspace edit command and its draft revision committed atomically (F2.5 T2.5.2; only committed commands are journaled).</summary>
    public const string WorkspaceCommandCommitted = "workspace.command_committed";

    /// <summary>A workspace startup recovery ran and produced a reconciliation summary (F2.5 T2.5.3).</summary>
    public const string WorkspaceRecoveryCompleted = "workspace.recovery_completed";

    /// <summary>Every action slug in the taxonomy, for validation and documentation.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        AuthChallengeFailed,
        AuthForbidden,
        UserProvisioned,
        UserUpdated,
        ArtifactPublished,
        ArtifactQuarantined,
        AuditRead,
        AuditVerify,
        SystemConfigurationApplied,
        DiagnosticsRead,
        ClinicalRevisionContentUpdated,
        ClinicalRevisionConflictDenied,
        ClinicalRevisionApproved,
        ClinicalEditLeaseAcquired,
        ClinicalEditLeaseReleased,
        ClinicalEditLeaseDenied,
        ClinicalPlanMigrationRecorded,
        ClinicalStaleStateReconciled,
        ImportStaged,
        ImportResolutionRun,
        ImportPublished,
        ImportPublishRefused,
        InteropProfileRefreshed,
        InteropCapabilityRefused,
        OutboundTransferRecorded,
        OutboundAttemptStarted,
        OutboundDelivered,
        OutboundFailed,
        OutboundRetried,
        OutboundReconciliationFlagged,
        WorkspaceCommandCommitted,
        WorkspaceRecoveryCompleted,
    ];

    /// <summary>Returns true when the slug is a known taxonomy member.</summary>
    public static bool IsKnown(string action) =>
        All.Contains(action, StringComparer.Ordinal);
}
