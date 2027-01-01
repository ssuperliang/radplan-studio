namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Machine-readable interface capability profile for one configured interoperability source
/// (T2.3.3, TPS-FR-144). Recorded from the connector's declared capabilities at configuration or
/// refresh time and enforced by <see cref="InteropCapabilityRules"/> BEFORE any transfer: an
/// operation, SOP class or transfer syntax the profile does not declare is refused up front,
/// never discovered as a mid-transfer failure. Rows are operational evidence — overwritten only by
/// an explicit refresh, never mutated in place.
/// </summary>
public sealed class ConnectorCapabilityProfileRecord
{
    public Guid ProfileId { get; set; }

    /// <summary>Source kind (folder/dimse/dicomweb/custom-api); see import staging conventions.</summary>
    public string SourceKind { get; set; } = string.Empty;

    /// <summary>Site label for this source endpoint (deployment-assigned, opaque).</summary>
    public string SourceLabel { get; set; } = string.Empty;

    /// <summary>Connector SDK contract version the adapter declared.</summary>
    public string SdkVersion { get; set; } = string.Empty;

    /// <summary>Adapter implementation name from the connector provenance.</summary>
    public string AdapterName { get; set; } = string.Empty;

    /// <summary>Adapter implementation version from the connector provenance.</summary>
    public string AdapterVersion { get; set; } = string.Empty;

    public bool SupportsQuery { get; set; }

    public bool SupportsRetrieve { get; set; }

    public bool SupportsStore { get; set; }

    public bool SupportsPush { get; set; }

    /// <summary>Declared SOP Class UIDs (empty list = kind carries no class semantics).</summary>
    public List<string> SupportedSopClasses { get; set; } = [];

    /// <summary>Declared DICOM Transfer Syntax UIDs.</summary>
    public List<string> SupportedTransferSyntaxes { get; set; } = [];

    /// <summary>Declared protocol/profile labels (C-FIND, QIDO-RS, custom-json/1, …).</summary>
    public List<string> Protocols { get; set; } = [];

    /// <summary>
    /// Pinned profiles are verified evidence and refuse silent refreshes; refreshing (or
    /// unpinning) them requires an explicit operator acknowledgement (compliance-visible, never
    /// automatic).
    /// </summary>
    public bool Pinned { get; set; }

    public string RecordedByIdentity { get; set; } = string.Empty;

    public DateTimeOffset RecordedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Operations guarded by capability profiles (mirrors the connector SDK operations).</summary>
public enum InteropCapabilityOperation
{
    Discover,
    Query,
    Retrieve,
    Store,
    Push,
}
