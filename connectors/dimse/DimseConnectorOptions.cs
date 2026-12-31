namespace RadPlan.Connectors.Dimse;

/// <summary>
/// Configuration for the DIMSE source adapter (local AE titles, remote AE/host/port, and
/// boundary-level timeout/retry controls). Bound from application configuration by the composition
/// root (T2.2.4).
/// </summary>
public sealed class DimseConnectorOptions
{
    /// <summary>Local (calling) AE title used when acting as an SCU.</summary>
    public string CallingAeTitle { get; set; } = "RADPLAN";

    /// <summary>Remote (called) AE title.</summary>
    public string RemoteAeTitle { get; set; } = string.Empty;

    /// <summary>Remote host.</summary>
    public string RemoteHost { get; set; } = string.Empty;

    /// <summary>Remote DICOM port.</summary>
    public int RemotePort { get; set; } = 104;

    /// <summary>Per-request timeout (association + request).</summary>
    public int RequestTimeoutSeconds { get; set; } = 60;

    /// <summary>Maximum retry attempts for transient failures (beyond the first try).</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>Delay between retry attempts.</summary>
    public int RetryDelayMilliseconds { get; set; } = 250;
}
