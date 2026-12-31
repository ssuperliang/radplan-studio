namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Full parsed header of one DICOM instance, produced by a connector parser and consumed by the
/// staged import pipeline (T2.2.4) for patient/issuer validation, reference resolution and
/// canonical-object mapping. Identity fields are typed so identity reconciliation can branch on
/// them without string parsing.
///
/// <para>PHI WARNING: <see cref="PatientId"/>, <see cref="PatientIdIssuer"/>, <see cref="PatientName"/>,
/// <see cref="PatientBirthDate"/> and <see cref="PatientSex"/> are protected health information.
/// They must never be written to logs, diagnostics, metrics or audit events — those surfaces carry
/// opaque <see cref="SourceId"/> values or SHA-256 hashes only.</para>
/// </summary>
public sealed record DicomInstanceHeader(
    /// <summary>Opaque connector-assigned identifier for this object; never PHI.</summary>
    string SourceId,

    SourceKind Source,

    // Patient identity (PHI — never log).
    string? PatientId,
    string? PatientIdIssuer,
    string? PatientName,
    string? PatientBirthDate,
    string? PatientSex,

    // Study / series.
    string? StudyInstanceUid,
    string? SeriesInstanceUid,
    string? StudyDate,
    string? StudyDescription,
    string? SeriesDescription,

    // Instance.
    string? SopInstanceUid,
    string? SopClassUid,
    string? Modality,
    string? TransferSyntaxUid,
    string? InstanceNumber,
    string? FrameOfReferenceUid,

    /// <summary>
    /// SOP Instance UIDs referenced by this object (RTSS contour images, plan structure set / image
    /// references, dose plan reference, registration sources). Resolution happens in the import
    /// pipeline; the connector only reports the raw references.
    /// </summary>
    IReadOnlyList<string> ReferencedSopInstanceUids,

    long ByteLength,

    /// <summary>Lowercase hex SHA-256 of the raw object bytes.</summary>
    string ChecksumSha256,

    /// <summary>Source location hint (relative path for folder, AE/endpoint for remote); display data.</summary>
    string? SourceLocation,

    IReadOnlyList<SourceDiagnostic> Diagnostics);
