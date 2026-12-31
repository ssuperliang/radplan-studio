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
        415 => UnsupportedMediaType,
        429 => RateLimited,
        503 => ServiceUnavailable,
        >= 500 => InternalError,
        _ => "http_" + statusCode.ToString(CultureInfo.InvariantCulture),
    };
}
