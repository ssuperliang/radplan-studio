using System.Security.Cryptography;
using FellowOakDicom;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

namespace RadPlan.Connectors.DicomFolder;

/// <summary>
/// Parses DICOM Part 10 bytes into a <see cref="DicomInstanceHeader"/> and a content SHA-256. The
/// parser is defensive: malformed or non-conformant input produces a header carrying structured
/// diagnostics rather than throwing, so an interrupted or mixed import never corrupts state. PHI
/// fields are extracted only into the typed header for downstream identity reconciliation and are
/// never logged.
/// </summary>
public sealed class DicomInstanceParser
{
    /// <summary>Parses raw bytes into a header. Never throws for malformed input.</summary>
    public DicomInstanceHeader Parse(string sourceId, string? sourceLocation, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(bytes);

        var checksum = ComputeSha256(bytes);
        var diagnostics = new List<SourceDiagnostic>();

        DicomFile file;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            file = DicomFile.Open(stream);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return HeaderForFailure(sourceId, sourceLocation, bytes.Length, checksum,
                $"dicom.parse_failed: {ex.GetType().Name}.");
        }

        var ds = file.Dataset;
        string? Get(DicomTag tag) => ds.TryGetSingleValue<string>(tag, out var value) ? value : null;

        var sopInstanceUid = Get(DicomTag.SOPInstanceUID);
        var sopClassUid = Get(DicomTag.SOPClassUID);
        if (string.IsNullOrWhiteSpace(sopInstanceUid))
        {
            diagnostics.Add(new SourceDiagnostic("dicom.missing_sop_instance_uid", "DICOM instance has no SOP Instance UID."));
        }

        if (string.IsNullOrWhiteSpace(sopClassUid))
        {
            diagnostics.Add(new SourceDiagnostic("dicom.missing_sop_class_uid", "DICOM instance has no SOP Class UID."));
        }

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        CollectReferencedSopInstanceUids(ds, referenced);

        var transferSyntax = file.FileMetaInfo?.TransferSyntax?.UID?.UID
            ?? file.Dataset.InternalTransferSyntax.UID.UID;

        return new DicomInstanceHeader(
            SourceId: sourceId,
            Source: SourceKind.Folder,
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
            ByteLength: bytes.Length,
            ChecksumSha256: checksum,
            SourceLocation: sourceLocation,
            Diagnostics: diagnostics);
    }

    private static DicomInstanceHeader HeaderForFailure(
        string sourceId, string? sourceLocation, long byteLength, string checksum, string diagnostic)
    {
        return new DicomInstanceHeader(
            SourceId: sourceId,
            Source: SourceKind.Folder,
            PatientId: null,
            PatientIdIssuer: null,
            PatientName: null,
            PatientBirthDate: null,
            PatientSex: null,
            StudyInstanceUid: null,
            SeriesInstanceUid: null,
            StudyDate: null,
            StudyDescription: null,
            SeriesDescription: null,
            SopInstanceUid: null,
            SopClassUid: null,
            Modality: null,
            TransferSyntaxUid: null,
            InstanceNumber: null,
            FrameOfReferenceUid: null,
            ReferencedSopInstanceUids: [],
            ByteLength: byteLength,
            ChecksumSha256: checksum,
            SourceLocation: sourceLocation,
            Diagnostics: [new SourceDiagnostic("dicom.parse_failed", diagnostic)]);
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

    private static string ComputeSha256(byte[] bytes)
    {
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }
}
