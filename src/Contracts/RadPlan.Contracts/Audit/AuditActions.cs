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
    ];

    /// <summary>Returns true when the slug is a known taxonomy member.</summary>
    public static bool IsKnown(string action) =>
        All.Contains(action, StringComparer.Ordinal);
}
