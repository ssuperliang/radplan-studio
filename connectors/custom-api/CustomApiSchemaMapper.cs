namespace RadPlan.Connectors.CustomApi;

using System.Security.Cryptography;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Maps a site <see cref="CustomApiObjectManifest"/> onto the connector header contract with
/// schema validation (T2.3.2, entry review D2). The mapper never invents or repairs values:
/// missing/invalid fields become typed diagnostics carried on the header so the staged import
/// pipeline quarantines the object — it is the exact same header type the DICOM connectors emit,
/// which is what guarantees a custom source produces the same canonical graph as DICOM.
/// </summary>
public static class CustomApiSchemaMapper
{
    /// <summary>
    /// Modalities whose DICOM IODs carry an instance-level Frame of Reference UID. RT structure
    /// sets and plans express their frame via reference sequences instead (exactly like the
    /// DICOM parser sees them), so requiring an instance-level frame here would diverge the
    /// canonical graph from the DICOM path.
    /// </summary>
    private static readonly HashSet<string> SpatialModalities = new(StringComparer.OrdinalIgnoreCase)
    {
        "CT", "MR", "PT", "RTIMAGE", "RTDOSE", "REG",
    };

    /// <summary>
    /// Maps one manifest plus its resolved payload bytes to a validated header. Checksum
    /// verification happens only when <paramref name="verifyChecksum"/> is set (payload present);
    /// list views without bytes skip it.
    /// </summary>
    public static DicomInstanceHeader Map(
        string sourceId,
        CustomApiObjectManifest manifest,
        byte[] bytes,
        string? sourceLocation = null,
        bool verifyChecksum = true)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(bytes);

        var diagnostics = new List<SourceDiagnostic>();

        // Required identity/UID fields. Missing fields keep the object on the quarantine path —
        // the pipeline branches on diagnostics; the connector does not silently fill values.
        Require(manifest.PatientIdentifier, "patientIdentifier", diagnostics);
        Require(manifest.PatientIdentifierIssuer, "patientIdentifierIssuer", diagnostics);
        var studyUid = RequireUid(manifest.StudyInstanceUid, "studyInstanceUid", diagnostics);
        var seriesUid = RequireUid(manifest.SeriesInstanceUid, "seriesInstanceUid", diagnostics);
        var sopUid = RequireUid(manifest.SopInstanceUid, "sopInstanceUid", diagnostics);
        RequireUid(manifest.SopClassUid, "sopClassUid", diagnostics);
        var modality = Require(manifest.Modality, "modality", diagnostics);
        RequireUid(manifest.TransferSyntaxUid, "transferSyntaxUid", diagnostics);

        var frameOfReference = manifest.FrameOfReferenceUid;
        if (string.IsNullOrWhiteSpace(frameOfReference)
            && modality is not null
            && SpatialModalities.Contains(modality))
        {
            diagnostics.Add(new SourceDiagnostic(
                "customapi.frame_of_reference_missing",
                $"Manifest for modality {modality} carries no frameOfReferenceUid; spatial data cannot be validated."));
        }

        // Optional-declared checksums are verified fail-closed (entry review D2): a mismatch is a
        // transport/integrity fault, not a schema problem — fail before anything is staged.
        if (verifyChecksum && bytes.Length > 0 && !string.IsNullOrWhiteSpace(manifest.ChecksumSha256))
        {
            var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(manifest.ChecksumSha256.Trim(), actual, StringComparison.Ordinal))
            {
                throw new ConnectorIntegrityException(
                    $"Custom API payload checksum mismatch for object {sopUid ?? sourceId}: manifest "
                    + "declared a SHA-256 that the payload does not match.");
            }
        }

        var normalizedModality = modality?.Trim().ToUpperInvariant();

        return new DicomInstanceHeader(
            SourceId: sourceId,
            Source: SourceKind.CustomApi,
            PatientId: EmptyToNull(manifest.PatientIdentifier),
            PatientIdIssuer: EmptyToNull(manifest.PatientIdentifierIssuer),
            PatientName: EmptyToNull(manifest.PatientName),
            PatientBirthDate: EmptyToNull(manifest.PatientBirthDate),
            PatientSex: EmptyToNull(manifest.PatientSex),
            StudyInstanceUid: studyUid,
            SeriesInstanceUid: seriesUid,
            StudyDate: EmptyToNull(manifest.StudyDate),
            StudyDescription: EmptyToNull(manifest.StudyDescription),
            SeriesDescription: EmptyToNull(manifest.SeriesDescription),
            SopInstanceUid: sopUid,
            SopClassUid: EmptyToNull(manifest.SopClassUid),
            Modality: normalizedModality,
            TransferSyntaxUid: EmptyToNull(manifest.TransferSyntaxUid),
            InstanceNumber: EmptyToNull(manifest.InstanceNumber),
            FrameOfReferenceUid: EmptyToNull(frameOfReference),
            ReferencedSopInstanceUids: manifest.ReferencedSopInstanceUids
                .Where(uid => !string.IsNullOrWhiteSpace(uid))
                .Select(uid => uid.Trim())
                .ToList(),
            ByteLength: bytes.LongLength,
            ChecksumSha256: Convert.ToHexStringLower(SHA256.HashData(bytes)),
            SourceLocation: sourceLocation,
            Diagnostics: diagnostics);
    }

    private static string? Require(string? value, string field, List<SourceDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            diagnostics.Add(new SourceDiagnostic(
                "customapi.field_missing",
                $"Manifest is missing the required field {field}; the object will be quarantined."));
            return null;
        }

        return value.Trim();
    }

    private static string? RequireUid(string? value, string field, List<SourceDiagnostic> diagnostics)
    {
        var required = Require(value, field, diagnostics);
        if (required is not null && !IsValidUid(required))
        {
            diagnostics.Add(new SourceDiagnostic(
                "customapi.uid_invalid",
                $"Manifest field {field} is not a syntactically valid DICOM UID."));
            return null;
        }

        return required;
    }

    /// <summary>DICOM UID syntax: digits and dots, no leading/trailing dot, at most 64 characters.</summary>
    private static bool IsValidUid(string value) =>
        value.Length <= 64
        && value.All(c => char.IsAsciiDigit(c) || c == '.')
        && !value.StartsWith(".", StringComparison.Ordinal)
        && !value.EndsWith(".", StringComparison.Ordinal)
        && !value.Contains("..", StringComparison.Ordinal);

    private static string? EmptyToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
