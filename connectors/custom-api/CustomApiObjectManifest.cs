namespace RadPlan.Connectors.CustomApi;

/// <summary>
/// JSON object manifest exposed by a site's custom data API (T2.3.2, entry review D2). Fields use
/// camelCase JSON names via <see cref="System.Text.Json.JsonSerializer"/> and map 1:1 onto the
/// connector header contract — the adapter never invents or repairs values. Either
/// <c>contentBase64</c> (inline) or <c>contentUrl</c> (absolute fetch URL, restricted to the
/// configured base origin) carries the object payload.
/// </summary>
public sealed record CustomApiObjectManifest
{
    // Patient identity (PHI — mapped into the typed header only, never logged).
    public string? PatientIdentifier { get; init; }
    public string? PatientIdentifierIssuer { get; init; }
    public string? PatientName { get; init; }
    public string? PatientBirthDate { get; init; }
    public string? PatientSex { get; init; }

    // Study / series.
    public string? StudyInstanceUid { get; init; }
    public string? SeriesInstanceUid { get; init; }
    public string? StudyDate { get; init; }
    public string? StudyDescription { get; init; }
    public string? SeriesDescription { get; init; }

    // Instance.
    public string? SopInstanceUid { get; init; }
    public string? SopClassUid { get; init; }
    public string? Modality { get; init; }
    public string? TransferSyntaxUid { get; init; }
    public string? InstanceNumber { get; init; }
    public string? FrameOfReferenceUid { get; init; }

    /// <summary>SOP Instance UIDs referenced by this object (contours, plan structure set, …).</summary>
    public IReadOnlyList<string> ReferencedSopInstanceUids { get; init; } = [];

    /// <summary>Inline payload (base64); used when the site returns bytes with the manifest.</summary>
    public string? ContentBase64 { get; init; }

    /// <summary>Absolute fetch URL for the payload; must share the configured base origin.</summary>
    public string? ContentUrl { get; init; }

    /// <summary>Optional SHA-256 of the payload (lowercase hex); verified when present, fail-closed.</summary>
    public string? ChecksumSha256 { get; init; }
}
