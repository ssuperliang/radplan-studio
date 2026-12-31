namespace RadPlan.Connectors.DicomFolder;

/// <summary>
/// Configuration for the DICOM folder source adapter. Bound from application configuration by the
/// composition root (T2.2.4); validated before use.
/// </summary>
public sealed class DicomFolderOptions
{
    /// <summary>Root folder to scan. Must be an existing directory.</summary>
    public string RootPath { get; set; } = string.Empty;

    /// <summary>Recurse into subdirectories.</summary>
    public bool Recursive { get; set; } = true;

    /// <summary>File pattern filter applied during the scan (default <c>*</c>).</summary>
    public string SearchPattern { get; set; } = "*";

    /// <summary>Whether to verify content hashes again when fetching (defence in depth; default on).</summary>
    public bool VerifyChecksumOnFetch { get; set; } = true;
}
