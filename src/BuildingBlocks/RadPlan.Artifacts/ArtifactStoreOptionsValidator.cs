using Microsoft.Extensions.Options;

namespace RadPlan.Artifacts;

public sealed class ArtifactStoreOptionsValidator : IValidateOptions<ArtifactStoreOptions>
{
    public ValidateOptionsResult Validate(string? name, ArtifactStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        if (!string.Equals(options.Backend, "FileSystem", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(options.Backend, "S3", StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("Artifacts:Backend must be 'FileSystem' or 'S3'.");
        }

        if (string.Equals(options.Backend, "FileSystem", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(options.RootDirectory))
        {
            failures.Add("Artifacts:RootDirectory is required for the FileSystem backend.");
        }

        if (string.Equals(options.Backend, "S3", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(options.ServiceUrl, UriKind.Absolute, out var uri))
            {
                failures.Add("Artifacts:ServiceUrl must be an absolute URL for the S3 backend.");
            }
            else if (options.RequireHttps && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                failures.Add("Artifacts:ServiceUrl must use HTTPS (set Artifacts:RequireHttps=false only for local evaluation).");
            }

            if (string.IsNullOrWhiteSpace(options.Bucket))
            {
                failures.Add("Artifacts:Bucket is required for the S3 backend.");
            }

            if (string.IsNullOrWhiteSpace(options.AccessKey) || string.IsNullOrWhiteSpace(options.SecretKey))
            {
                failures.Add("Artifacts:AccessKey and Artifacts:SecretKey are required for the S3 backend; inject them through environment or secret configuration.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
