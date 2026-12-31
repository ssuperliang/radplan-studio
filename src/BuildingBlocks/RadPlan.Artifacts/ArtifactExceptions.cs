namespace RadPlan.Artifacts;

/// <summary>Base class for artifact failures; <see cref="Code"/> is stable and safe to expose.</summary>
public class ArtifactException : Exception
{
    public ArtifactException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class ArtifactNotFoundException : ArtifactException
{
    public ArtifactNotFoundException(string sha256, string? detail = null)
        : base("artifact_not_found", detail ?? $"Artifact '{sha256}' was not found in the artifact store.")
    {
        Sha256 = sha256;
    }

    public string Sha256 { get; }
}

public sealed class ArtifactIntegrityException : ArtifactException
{
    public ArtifactIntegrityException(string message, Exception? innerException = null)
        : base("artifact_integrity_failed", message, innerException)
    {
    }
}
