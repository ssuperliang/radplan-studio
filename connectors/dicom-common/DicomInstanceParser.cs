using System.Security.Cryptography;
using FellowOakDicom;
using RadPlan.Modules.Interoperability.Contracts.Connectors;

namespace RadPlan.Connectors.DicomCommon;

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
    public DicomInstanceHeader Parse(string sourceId, SourceKind source, string? sourceLocation, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(bytes);

        var checksum = ComputeSha256(bytes);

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
            return HeaderForFailure(sourceId, source, sourceLocation, bytes.Length, checksum,
                $"dicom.parse_failed: {ex.GetType().Name}.");
        }

        var transferSyntax = file.FileMetaInfo?.TransferSyntax?.UID?.UID
            ?? file.Dataset.InternalTransferSyntax?.UID?.UID;

        var header = DicomDatasetHeaderFactory.FromDataset(
            sourceId, source, sourceLocation, file.Dataset, bytes.Length, checksum);
        return header with { TransferSyntaxUid = transferSyntax ?? header.TransferSyntaxUid };
    }

    private static DicomInstanceHeader HeaderForFailure(
        string sourceId, SourceKind source, string? sourceLocation, long byteLength, string checksum, string diagnostic)
    {
        return new DicomInstanceHeader(
            SourceId: sourceId,
            Source: source,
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

    private static string ComputeSha256(byte[] bytes)
    {
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hash);
    }
}
