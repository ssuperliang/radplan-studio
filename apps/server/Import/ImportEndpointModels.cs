using RadPlan.Modules.Interoperability.Contracts.Connectors;
using RadPlan.Persistence.Clinical;

namespace RadPlan.Server.Import;

/// <summary>Wire models for the staged import API (F2.2 T2.2.4). PHI never appears here.</summary>
public static class ImportEndpointModels
{
    public const int MaxInstancesPerRequest = 2000;
    public const int MaxInstanceBytes = 64 * 1024 * 1024;

    /// <summary>Maps a client-supplied source kind to the connector source enumeration (fail closed).</summary>
    public static bool TryNormalizeSourceKind(string? value, out string normalized)
    {
        normalized = (value?.Trim().ToLowerInvariant()) switch
        {
            "folder" => SourceKindWire.Folder,
            "dimse" => SourceKindWire.Dimse,
            "dicomweb" => SourceKindWire.DicomWeb,
            "custom-api" => SourceKindWire.CustomApi,
            _ => string.Empty,
        };
        return !string.IsNullOrEmpty(normalized);
    }

    public static string ToWireValue(SourceKind source) => source switch
    {
        SourceKind.Folder => SourceKindWire.Folder,
        SourceKind.Dimse => SourceKindWire.Dimse,
        SourceKind.DicomWeb => SourceKindWire.DicomWeb,
        SourceKind.CustomApi => SourceKindWire.CustomApi,
        _ => source.ToString().ToLowerInvariant(),
    };

    public static string ToWireValue(StagedObjectState state) => state switch
    {
        StagedObjectState.Quarantined => "quarantined",
        StagedObjectState.Conflicting => "conflicting",
        StagedObjectState.Unresolved => "unresolved",
        StagedObjectState.Partial => "partial",
        StagedObjectState.Complete => "complete",
        StagedObjectState.Published => "published",
        _ => state.ToString(),
    };

    public static string ToWireValue(ImportBatchStatus status) => status switch
    {
        ImportBatchStatus.Staging => "staging",
        ImportBatchStatus.Ready => "ready",
        ImportBatchStatus.Partial => "partial",
        ImportBatchStatus.Blocked => "blocked",
        ImportBatchStatus.Published => "published",
        _ => status.ToString(),
    };

    public static SourceKind ToConnectorKind(string normalizedSourceKind) => normalizedSourceKind switch
    {
        SourceKindWire.Dimse => SourceKind.Dimse,
        SourceKindWire.DicomWeb => SourceKind.DicomWeb,
        SourceKindWire.CustomApi => SourceKind.CustomApi,
        _ => SourceKind.Folder,
    };

    public static ImportStagedInstanceView ToView(StagedInstanceView instance) => new(
        instance.StagedInstanceId,
        instance.SourceKind,
        instance.SourceLocation,
        instance.StudyInstanceUid,
        instance.SeriesInstanceUid,
        instance.SopInstanceUid,
        instance.SopClassUid,
        instance.Modality,
        instance.TransferSyntaxUid,
        instance.FrameOfReferenceUid,
        instance.ByteLength,
        instance.ChecksumSha256,
        ToWireValue(instance.ObjectState),
        instance.Diagnostics.Select(d => d.ToString()).ToList(),
        instance.CreatedAt);

    public static ImportBatchStatusView ToView(ImportBatchView batch) => new(
        batch.BatchId,
        batch.SourceKind,
        batch.SourceLabel,
        ToWireValue(batch.Status),
        batch.Total,
        batch.Complete,
        batch.Partial,
        batch.Unresolved,
        batch.Conflicting,
        batch.Quarantined,
        batch.Published,
        batch.CreatedAt,
        batch.PublishedAt,
        batch.Instances.Select(ToView).ToList());

    private static class SourceKindWire
    {
        public const string Folder = "folder";
        public const string Dimse = "dimse";
        public const string DicomWeb = "dicomweb";
        public const string CustomApi = "custom-api";
    }
}

/// <summary>Request body for staging parsed-on-server DICOM instances.</summary>
public sealed record ImportStageRequest(
    string? SourceKind,
    string? SourceLabel,
    IReadOnlyList<ImportStageInstancePayload> Instances);

/// <summary>One raw DICOM Part 10 payload; the server parses it inside the trust boundary.</summary>
public sealed record ImportStageInstancePayload(string? SourceLocation, string? ContentBase64);

/// <summary>PHI-free staged instance wire view.</summary>
public sealed record ImportStagedInstanceView(
    Guid StagedInstanceId,
    string SourceKind,
    string? SourceLocation,
    string? StudyInstanceUid,
    string? SeriesInstanceUid,
    string? SopInstanceUid,
    string? SopClassUid,
    string? Modality,
    string? TransferSyntaxUid,
    string? FrameOfReferenceUid,
    long ByteLength,
    string ChecksumSha256,
    string ObjectState,
    IReadOnlyList<string> Diagnostics,
    DateTimeOffset CreatedAt);

/// <summary>PHI-free staged batch wire view (T2.2.5 status/progress data).</summary>
public sealed record ImportBatchStatusView(
    Guid BatchId,
    string SourceKind,
    string? SourceLabel,
    string Status,
    int Total,
    int Complete,
    int Partial,
    int Unresolved,
    int Conflicting,
    int Quarantined,
    int Published,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<ImportStagedInstanceView> Instances);

/// <summary>Publish request: optional instance selection plus the idempotency key (F2.1 semantics).</summary>
public sealed record ImportPublishRequest(IReadOnlyList<Guid>? InstanceIds, string? IdempotencyKey);

/// <summary>Staging outcome wire view (status as wire string, diagnostics as readable lines).</summary>
public sealed record ImportStageWire(
    Guid BatchId,
    string Status,
    int Staged,
    int DuplicatesAbsorbed,
    int Collisions,
    IReadOnlyList<string> Diagnostics);

/// <summary>Resolution outcome wire view.</summary>
public sealed record ImportResolutionWire(
    Guid BatchId,
    string Status,
    int Resolved,
    IReadOnlyList<string> Diagnostics);
