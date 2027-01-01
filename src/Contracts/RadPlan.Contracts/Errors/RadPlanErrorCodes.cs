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

    /// <summary>Approval refused because the revision manifest still reports unsupported plan features (F2.1 T2.1.6).</summary>
    public const string UnsupportedFeaturesPending = "unsupported_features_pending";

    /// <summary>Staged import publish refused: flagged instances (unresolved references, conflicts, quarantine) remain non-releasable (F2.2 T2.2.4 red line).</summary>
    public const string ImportPublishRefused = "import_publish_refused";

    /// <summary>Capability profile is pinned evidence and refuses silent refresh (F2.3 T2.3.3).</summary>
    public const string CapabilityProfilePinned = "capability_profile_pinned";

    /// <summary>Capability pre-flight refused the operation/SOP class/transfer syntax before transfer (F2.3 T2.3.3, TPS-FR-144).</summary>
    public const string CapabilityOperationRefused = "interop.operation_unsupported";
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
