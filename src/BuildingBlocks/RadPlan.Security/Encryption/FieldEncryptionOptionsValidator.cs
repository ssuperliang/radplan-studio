using Microsoft.Extensions.Options;
using RadPlan.Security.Secrets;

namespace RadPlan.Security.Encryption;

/// <summary>
/// Validates configured field-encryption keys at startup: when an active key id is set, every key
/// reference must resolve to a base64 32-byte key and the active key must exist. An empty active
/// key id leaves encryption disabled (operations fail closed when invoked).
/// </summary>
public sealed class FieldEncryptionOptionsValidator : IValidateOptions<FieldEncryptionOptions>
{
    private readonly ISecretResolver _resolver;

    public FieldEncryptionOptionsValidator(ISecretResolver resolver) => _resolver = resolver;

    public ValidateOptionsResult Validate(string? name, FieldEncryptionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ActiveKeyId))
        {
            return ValidateOptionsResult.Success;
        }

        try
        {
            _ = new FieldEncryptionService(Options.Create(options), _resolver);
            return ValidateOptionsResult.Success;
        }
        catch (FieldEncryptionException exception)
        {
            return ValidateOptionsResult.Fail(exception.Message);
        }
    }
}
