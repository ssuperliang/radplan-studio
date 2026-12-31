namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Server-side query against a remote source (DIMSE C-FIND / DICOMweb QIDO-RS). Keys are DICOM
/// keyword names (e.g. <c>PatientID</c>, <c>StudyInstanceUID</c>, <c>Modality</c>); values are
/// exact or wildcard matches. The connector translates keys to protocol-specific matching without
/// interpreting them clinically. Keys and values must be PHI-free in logs (values may contain PHI
/// and are therefore never logged).
/// </summary>
public sealed record SourceQuery(IReadOnlyDictionary<string, string> Keys, string? QueryLevel = null)
{
    public SourceQuery()
        : this(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
    {
    }
}

/// <summary>Optional scope for discovery (a folder path, AE title or endpoint override).</summary>
public sealed record SourceDiscoveryRequest(string? Scope = null, SourceQuery? Query = null);

/// <summary>Identifiers used to fetch exactly one DICOM object.</summary>
public sealed record DicomFetchRequest(
    string StudyInstanceUid,
    string? SeriesInstanceUid = null,
    string? SopInstanceUid = null);

/// <summary>Result of fetching one object: summary (PHI-free) + full header + raw bytes.</summary>
public sealed record DicomFetchResult(
    DicomObjectSummary Summary,
    DicomInstanceHeader Header,
    byte[] Bytes);

/// <summary>One object to push to a remote (C-STORE SCU / STOW-RS).</summary>
public sealed record DicomImportPayload(string SourceId, byte[] Bytes, DicomInstanceHeader? Header = null);

/// <summary>Request to push a batch of objects to a remote.</summary>
public sealed record DicomImportRequest(IReadOnlyList<DicomImportPayload> Objects);

/// <summary>Outcome of a push: accepted/rejected source ids plus PHI-free diagnostics.</summary>
public sealed record DicomImportResult(
    string OperationId,
    IReadOnlyList<string> AcceptedSourceIds,
    IReadOnlyList<string> RejectedSourceIds,
    IReadOnlyList<SourceDiagnostic> Diagnostics);
