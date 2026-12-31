namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Kind of DICOM/clinical data source behind a <see cref="ISourceConnector"/> adapter (ADR-012:
/// unified source adapters for folder/DIMSE/DICOMweb/custom API).
/// </summary>
public enum SourceKind
{
    /// <summary>Local or network folder scanned for DICOM Part 10 files.</summary>
    Folder,

    /// <summary>DICOM DIMSE service (C-ECHO/C-FIND/C-MOVE/C-GET/C-STORE).</summary>
    Dimse,

    /// <summary>DICOMweb service (QIDO-RS/WADO-RS/STOW-RS).</summary>
    DicomWeb,

    /// <summary>Site-specific versioned data API.</summary>
    CustomApi,
}
