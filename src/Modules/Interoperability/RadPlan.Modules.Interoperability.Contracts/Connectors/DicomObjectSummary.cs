namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// PHI-free summary of one discovered/queried DICOM object. Carries stable identifiers and an
/// integrity checksum only — never patient names, identifiers, dates of birth or sex. This is the
/// shape returned by discovery/query so lists, logs and progress can be rendered without exposing
/// PHI.
/// </summary>
public sealed record DicomObjectSummary(
    /// <summary>Opaque connector-assigned identifier for this object (a GUID or equivalent); never PHI.</summary>
    string SourceId,

    SourceKind Source,
    string? StudyInstanceUid,
    string? SeriesInstanceUid,
    string? SopInstanceUid,
    string? SopClassUid,
    string? Modality,
    string? TransferSyntaxUid,
    long ByteLength,

    /// <summary>Lowercase hex SHA-256 of the raw object bytes.</summary>
    string ChecksumSha256);
