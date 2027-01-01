namespace RadPlan.Connectors.CustomApi;

/// <summary>
/// Options for the custom API source adapter (F2.3 T2.3.2). Secrets (tokens, keys, passwords) are
/// supplied by configuration at runtime — never baked into code or logs.
/// </summary>
public sealed class CustomApiConnectorOptions
{
    /// <summary>HTTPS base URL of the site's custom data API, e.g. <c>https://rhis.site.example/api/v1</c>.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>Bearer token for the <c>Authorization</c> header (preferred over basic auth).</summary>
    public string BearerToken { get; set; } = string.Empty;

    /// <summary>Basic auth user name (used when no bearer token is configured).</summary>
    public string BasicUserName { get; set; } = string.Empty;

    /// <summary>Basic auth password (used when no bearer token is configured).</summary>
    public string BasicPassword { get; set; } = string.Empty;

    /// <summary>API-key header name (e.g. <c>X-Api-Key</c>); used when configured alongside auth.</summary>
    public string ApiKeyHeaderName { get; set; } = string.Empty;

    /// <summary>API-key header value.</summary>
    public string ApiKeyHeaderValue { get; set; } = string.Empty;

    /// <summary>Per-request timeout in seconds.</summary>
    public int RequestTimeoutSeconds { get; set; } = 60;

    /// <summary>Maximum retries for transient failures (0 = no retries).</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>Base delay between retries; the policy grows it linearly per attempt.</summary>
    public int RetryDelayMilliseconds { get; set; } = 250;

    /// <summary>
    /// Explicit opt-in to a plaintext HTTP endpoint (no TLS). Deployment-only escape hatch for
    /// isolated lab networks; production configurations must use HTTPS (TPS-FR-145: no silent
    /// insecure downgrade — the default rejects HTTP).
    /// </summary>
    public bool AllowInsecureHttp { get; set; }
}
