using System.Globalization;

namespace RadPlan.Contracts.Errors;

/// <summary>
/// Canonical machine-readable error codes carried in the <c>code</c> member of every
/// RFC 9457 problem response. Clients branch on <c>code</c>, never on prose <c>title</c>/<c>detail</c>.
/// </summary>
public static class RadPlanErrorCodes
{
    public const string ValidationFailed = "validation_failed";
    public const string Unauthorized = "unauthorized";
    public const string Forbidden = "forbidden";
    public const string CapabilityUnavailable = "capability_unavailable";
    public const string NotFound = "not_found";
    public const string MethodNotAllowed = "method_not_allowed";
    public const string Conflict = "conflict";
    public const string RevisionConflict = "revision_conflict";
    public const string PreconditionFailed = "precondition_failed";

    /// <summary>Conditional clinical write was rejected because the request was not conditional: an If-Match revision token is required (fail closed, F2.1 T2.1.5).</summary>
    public const string PreconditionRequired = "precondition_required";

    /// <summary>An unexpired clinical edit lease held by another actor locks the object (F2.1 T2.1.5).</summary>
    public const string EditLeaseHeld = "edit_lease_held";

    /// <summary>The referenced clinical edit lease expired before renewal; acquire a new lease (F2.1 T2.1.5).</summary>
    public const string EditLeaseExpired = "edit_lease_expired";

    /// <summary>The clinical edit lease is held by another actor; only the holder may renew or release it (F2.1 T2.1.5).</summary>
    public const string EditLeaseNotHeld = "edit_lease_not_held";

    /// <summary>Historical (legacy) clinical revision: read-only; edit via migration into a new draft revision (F2.1 T2.1.6).</summary>
    public const string LegacyRevisionReadOnly = "legacy_revision_read_only";

    /// <summary>Clinical write/approval refused because operator downtime read-only mode is active or the authoritative store is unreachable (TPS-FR-188, F2.5 T2.5.4). Nothing was queued or mutated.</summary>
    public const string ClinicalDowntimeReadOnly = "clinical_downtime_read_only";

    /// <summary>Approval refused because the revision manifest still reports unsupported plan features (F2.1 T2.1.6).</summary>
    public const string UnsupportedFeaturesPending = "unsupported_features_pending";

    /// <summary>Staged import publish refused: flagged instances (unresolved references, conflicts, quarantine) remain non-releasable (F2.2 T2.2.4 red line).</summary>
    public const string ImportPublishRefused = "import_publish_refused";

    /// <summary>Capability profile is pinned evidence and refuses silent refresh (F2.3 T2.3.3).</summary>
    public const string CapabilityProfilePinned = "capability_profile_pinned";

    /// <summary>Capability pre-flight refused the operation before transfer (F2.3 T2.3.3, TPS-FR-144).</summary>
    public const string CapabilityOperationRefused = "interop.operation_unsupported";

    /// <summary>Capability pre-flight refused an undeclared SOP class before transfer (F2.3 T2.3.3, TPS-FR-144).</summary>
    public const string InteropSopClassUnsupported = "interop.sop_class_unsupported";

    /// <summary>Capability pre-flight refused an undeclared transfer syntax before transfer (F2.3 T2.3.3, TPS-FR-144).</summary>
    public const string InteropTransferSyntaxUnsupported = "interop.transfer_syntax_unsupported";

    /// <summary>Outbound transfer state transition is illegal (F2.3 T2.3.4 red line: failed transfers are never marked delivered).</summary>
    public const string OutboundInvalidTransition = "outbound.invalid_transition";

    /// <summary>Outbound transfer exhausted its bounded attempts (F2.3 T2.3.4).</summary>
    public const string OutboundAttemptsExhausted = "outbound.attempts_exhausted";

    /// <summary>Server-side checksum verification failed before a push (F2.3 T2.3.4 red line: never push unverified bytes).</summary>
    public const string OutboundChecksumMismatch = "outbound.checksum_mismatch";

    /// <summary>The resolved destination connector does not support push (F2.3 T2.3.4).</summary>
    public const string OutboundPushUnsupported = "outbound.push_unsupported";

    /// <summary>A destination receipt did not cover every payload ref (F2.3 T2.3.4, TPS-FR-142: never infer success).</summary>
    public const string OutboundReceiptMismatch = "outbound.receipt_mismatch";

    /// <summary>An idempotency key was replayed with a different payload than the recorded transfer (F2.3 T2.3.4).</summary>
    public const string OutboundIdempotencyConflict = "outbound.idempotency_conflict";

    /// <summary>Destination cannot verify pushed objects (connector lacks verification capability or the journal holds no object identities), so reconciliation cannot derive a fresh receipt; only an explicit reconciliation flag is possible (F2.3 T2.3.4).</summary>
    public const string OutboundVerificationUnsupported = "outbound.verification_unsupported";

    /// <summary>Destination verification query failed (transport/authentication/timeout); nothing was settled (F2.3 T2.3.4).</summary>
    public const string OutboundVerificationUnavailable = "outbound.verification_unavailable";

    public const string UnsupportedMediaType = "unsupported_media_type";
    public const string RateLimited = "rate_limited";
    public const string InternalError = "internal_error";
    public const string ServiceUnavailable = "service_unavailable";

    /// <summary>Artifact addressed by an unknown content hash.</summary>
    public const string ArtifactNotFound = "artifact_not_found";

    /// <summary>Stored artifact bytes failed integrity verification and were quarantined.</summary>
    public const string ArtifactIntegrityFailed = "artifact_integrity_failed";

    /// <summary>
    /// Maps a bare HTTP status code (for example a framework-generated 404) to a stable code.
    /// Unknown status codes fall back to <c>http_&lt;status&gt;</c> so the member is always present.
    /// </summary>
    public static string ForStatusCode(int statusCode) => statusCode switch
    {
        400 => ValidationFailed,
        401 => Unauthorized,
        403 => Forbidden,
        404 => NotFound,
        405 => MethodNotAllowed,
        409 => Conflict,
        412 => PreconditionFailed,
        423 => EditLeaseHeld,
        428 => PreconditionRequired,
        415 => UnsupportedMediaType,
        429 => RateLimited,
        503 => ServiceUnavailable,
        >= 500 => InternalError,
        _ => "http_" + statusCode.ToString(CultureInfo.InvariantCulture),
    };
}
