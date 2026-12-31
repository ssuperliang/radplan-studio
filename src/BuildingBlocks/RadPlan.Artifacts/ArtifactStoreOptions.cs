using System.ComponentModel.DataAnnotations;

namespace RadPlan.Artifacts;

/// <summary>Artifact store configuration bound from the <c>Artifacts</c> section.</summary>
public sealed class ArtifactStoreOptions
{
    public const string SectionName = "Artifacts";

    /// <summary><c>FileSystem</c> (default, local/standalone) or <c>S3</c> (S3-compatible object storage).</summary>
    [Required]
    public string Backend { get; set; } = "FileSystem";

    /// <summary>Root directory for the filesystem backend. Relative paths resolve against the server content root.</summary>
    public string RootDirectory { get; set; } = "data/artifacts";

    /// <summary>S3-compatible endpoint URL; required when Backend is S3.</summary>
    public string? ServiceUrl { get; set; }

    /// <summary>S3 bucket; required when Backend is S3.</summary>
    public string? Bucket { get; set; }

    /// <summary>S3 signing region; defaults to <c>us-east-1</c> for path-style compatible stores.</summary>
    public string Region { get; set; } = "us-east-1";

    /// <summary>S3 access key; deployments should inject via environment/secret, never commit.</summary>
    public string? AccessKey { get; set; }

    /// <summary>S3 secret key; deployments should inject via environment/secret, never commit.</summary>
    public string? SecretKey { get; set; }

    /// <summary>Use an HTTPS service URL; when false, plain HTTP is allowed only for local MinIO/evaluation.</summary>
    public bool RequireHttps { get; set; } = true;
}
