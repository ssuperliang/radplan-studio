namespace RadPlan.Security.Secrets;

/// <summary>
/// Wrapper for resolved secret material. Its string representation is always redacted so it can
/// be passed to logs or diagnostics safely; callers must explicitly call <see cref="Reveal"/> at
/// the point of use and must not log or serialize the revealed value.
/// </summary>
public sealed class SecretValue
{
    private readonly string _value;

    public SecretValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
    }

    public bool IsEmpty => string.IsNullOrEmpty(_value);

    /// <summary>Returns the raw secret. Never log, serialize or include this value in error messages.</summary>
    public string Reveal() => _value;

    /// <summary>Always redacted so accidental interpolation cannot leak the secret.</summary>
    public override string ToString() => "[redacted]";
}

/// <summary>Replaces known secret values with a fixed marker in log or diagnostic text.</summary>
public static class SecretRedactor
{
    public const string Marker = "[redacted]";

    public static string Redact(string? text, IEnumerable<SecretValue> secrets)
    {
        if (string.IsNullOrEmpty(text) || secrets is null)
        {
            return text ?? string.Empty;
        }

        var result = text;
        foreach (var secret in secrets)
        {
            if (secret is null || secret.IsEmpty)
            {
                continue;
            }

            var raw = secret.Reveal();
            if (raw.Length > 0 && result.Contains(raw, StringComparison.Ordinal))
            {
                result = result.Replace(raw, Marker, StringComparison.Ordinal);
            }
        }

        return result;
    }
}

/// <summary>Failure to resolve a secret reference; the message never contains secret values.</summary>
public sealed class SecretResolutionException : Exception
{
    public SecretResolutionException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>Stable codes: <c>secret_reference_invalid</c>, <c>secret_not_found</c>, <c>secret_unreadable</c>.</summary>
    public string Code { get; }
}
