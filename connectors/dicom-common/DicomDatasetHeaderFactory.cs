using FellowOakDicom;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

namespace RadPlan.Connectors.DicomCommon;

/// <summary>
/// Builds a <see cref="DicomInstanceHeader"/> from an already-parsed <see cref="DicomDataset"/> plus
/// content integrity metadata. Centralizes the DICOM tag extraction shared by every connector so
/// the folder parser (raw bytes) and DIMSE (already-parsed datasets) produce identical headers.
///
/// <para>PHI fields are extracted only into the typed header for downstream identity reconciliation;
/// they are never logged.</para>
/// </summary>
public static class DicomDatasetHeaderFactory
{
    /// <summary>Builds a header from a parsed dataset plus content hashing/length.</summary>
    public static DicomInstanceHeader FromDataset(
        string sourceId,
        SourceKind source,
        string? sourceLocation,
        DicomDataset dataset,
        long byteLength,
        string checksumSha256,
        IReadOnlyList<SourceDiagnostic>? extraDiagnostics = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(dataset);

        var diagnostics = new List<SourceDiagnostic>(extraDiagnostics ?? []);

        string? Get(DicomTag tag) => dataset.TryGetSingleValue<string>(tag, out var value) ? value : null;

        var sopInstanceUid = Get(DicomTag.SOPInstanceUID);
        if (string.IsNullOrWhiteSpace(sopInstanceUid))
        {
            diagnostics.Add(new SourceDiagnostic("dicom.missing_sop_instance_uid", "DICOM instance has no SOP Instance UID."));
        }

        var sopClassUid = Get(DicomTag.SOPClassUID);
        if (string.IsNullOrWhiteSpace(sopClassUid))
        {
            diagnostics.Add(new SourceDiagnostic("dicom.missing_sop_class_uid", "DICOM instance has no SOP Class UID."));
        }

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        CollectReferencedSopInstanceUids(dataset, referenced);

        var transferSyntax = dataset.InternalTransferSyntax?.UID?.UID;

        return new DicomInstanceHeader(
            SourceId: sourceId,
            Source: source,
            PatientId: Get(DicomTag.PatientID),
            PatientIdIssuer: Get(DicomTag.IssuerOfPatientID),
            PatientName: Get(DicomTag.PatientName),
            PatientBirthDate: Get(DicomTag.PatientBirthDate),
            PatientSex: Get(DicomTag.PatientSex),
            StudyInstanceUid: Get(DicomTag.StudyInstanceUID),
            SeriesInstanceUid: Get(DicomTag.SeriesInstanceUID),
            StudyDate: Get(DicomTag.StudyDate),
            StudyDescription: Get(DicomTag.StudyDescription),
            SeriesDescription: Get(DicomTag.SeriesDescription),
            SopInstanceUid: sopInstanceUid,
            SopClassUid: sopClassUid,
            Modality: Get(DicomTag.Modality),
            TransferSyntaxUid: transferSyntax,
            InstanceNumber: Get(DicomTag.InstanceNumber),
            FrameOfReferenceUid: Get(DicomTag.FrameOfReferenceUID),
            ReferencedSopInstanceUids: referenced.OrderBy(uid => uid, StringComparer.Ordinal).ToList(),
            ByteLength: byteLength,
            ChecksumSha256: checksumSha256,
            SourceLocation: sourceLocation,
            Diagnostics: diagnostics);
    }

    /// <summary>Recursively collects every ReferencedSOPInstanceUID (0008,1155) in the dataset, including nested sequences.</summary>
    public static IReadOnlyList<string> CollectReferencedSopInstanceUids(DicomDataset dataset)
    {
        var sink = new HashSet<string>(StringComparer.Ordinal);
        CollectReferencedSopInstanceUids(dataset, sink);
        return sink.OrderBy(uid => uid, StringComparer.Ordinal).ToList();
    }

    private static void CollectReferencedSopInstanceUids(DicomDataset dataset, HashSet<string> sink)
    {
        if (dataset.TryGetValues<string>(DicomTag.ReferencedSOPInstanceUID, out var uids))
        {
            foreach (var uid in uids)
            {
                if (!string.IsNullOrWhiteSpace(uid))
                {
                    sink.Add(uid);
                }
            }
        }

        foreach (var element in dataset)
        {
            if (element is DicomSequence sequence)
            {
                foreach (var item in sequence.Items)
                {
                    CollectReferencedSopInstanceUids(item, sink);
                }
            }
        }
    }
}
