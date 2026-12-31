namespace RadPlan.Connectors.DicomWeb;

/// <summary>
/// Configuration for the DICOMweb source adapter. Bound from application configuration by the
/// composition root (T2.2.4); validated before use. Credentials are never logged.
/// </summary>
public sealed class DicomWebConnectorOptions
{
    /// <summary>Base URL of the DICOMweb service, e.g. <c>https://host/dicomweb</c> (no trailing slash).</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>Bearer token sent as <c>Authorization: Bearer</c> when non-empty.</summary>
    public string BearerToken { get; set; } = string.Empty;

    /// <summary>Basic-auth user name when non-empty (paired with <see cref="BasicPassword"/>).</summary>
    public string BasicUserName { get; set; } = string.Empty;

    /// <summary>Basic-auth password (paired with <see cref="BasicUserName"/>).</summary>
    public string BasicPassword { get; set; } = string.Empty;

    /// <summary>Per-request timeout (applies to each HTTP request, including retries).</summary>
    public int RequestTimeoutSeconds { get; set; } = 60;

    /// <summary>Maximum retry attempts for transient failures (beyond the first try).</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>Delay between retry attempts.</summary>
    public int RetryDelayMilliseconds { get; set; } = 250;
}
