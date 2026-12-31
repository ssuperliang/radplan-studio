namespace RadPlan.Contracts.Artifacts;

/// <summary>Stable artifact states persisted in <c>platform.artifacts</c>.</summary>
public static class ArtifactStates
{
    public const string Published = "published";
    public const string Quarantined = "quarantined";
}

/// <summary>Public descriptor of an immutable, content-addressed artifact.</summary>
public sealed record ArtifactDocument(
    string Sha256,
    long ByteLength,
    string MediaType,
    DateTimeOffset CreatedAt);

/// <summary>Result of verifying an artifact's stored bytes against its content address.</summary>
public sealed record ArtifactVerificationResult(
    string Sha256,
    bool Exists,
    bool Valid,
    long ByteLength,
    string? Detail);
