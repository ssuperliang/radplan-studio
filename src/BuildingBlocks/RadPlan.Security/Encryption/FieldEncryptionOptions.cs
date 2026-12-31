namespace RadPlan.Security.Encryption;

/// <summary>
/// Configuration for AES-256-GCM field encryption. Keys are never stored in configuration
/// directly: each key id maps to a secret reference resolved by <c>ISecretResolver</c> (for example
/// <c>env:RADPLAN_ENCRYPTION_KEY_1</c> or <c>file:encryption-key-1</c>) whose value is a base64
/// encoded 32-byte key.
/// </summary>
public sealed class FieldEncryptionOptions
{
    public const string SectionName = "Encryption";

    /// <summary>Key id used for new ciphertext; empty disables field encryption (operations fail closed).</summary>
    public string ActiveKeyId { get; set; } = string.Empty;

    /// <summary>Mapping of key id to secret reference; keep old keys while ciphertext is re-encrypted.</summary>
    public Dictionary<string, string> Keys { get; set; } = new(StringComparer.Ordinal);
}
