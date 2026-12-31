namespace RadPlan.Persistence;

/// <summary>Row in <c>platform.artifacts</c>: metadata for an immutable content-addressed blob.</summary>
public sealed class ArtifactRecord
{
    public string Sha256 { get; set; } = string.Empty;

    public long ByteLength { get; set; }

    public string MediaType { get; set; } = string.Empty;

    public string StorageKey { get; set; } = string.Empty;

    public string State { get; set; } = "published";

    public DateTimeOffset CreatedAt { get; set; }
}
