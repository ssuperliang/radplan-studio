using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using RadPlan.Security.Secrets;

namespace RadPlan.Security.Encryption;

/// <summary>Failure of a field encryption/decryption operation; <see cref="Code"/> is stable and safe to expose.</summary>
public sealed class FieldEncryptionException : Exception
{
    public FieldEncryptionException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Field-level encryption with authenticated encryption and key rotation.</summary>
public interface IFieldEncryption
{
    bool IsConfigured { get; }

    /// <summary>Active key id used for new ciphertext; empty when encryption is not configured.</summary>
    string ActiveKeyId { get; }

    /// <summary>Encrypts plaintext with AES-256-GCM under the active key, binding it to <paramref name="context"/>.</summary>
    string Encrypt(string plaintext, string? context = null);

    /// <summary>Decrypts an envelope produced by <see cref="Encrypt"/> using the key id in the envelope.</summary>
    string Decrypt(string envelope, string? context = null);

    /// <summary>Decrypts with the envelope's key and re-encrypts with the active key (key rotation).</summary>
    string ReEncrypt(string envelope, string? context = null);

    /// <summary>Reads the key id from an envelope without decrypting; false for malformed envelopes.</summary>
    static bool TryGetKeyId(string? envelope, out string keyId)
    {
        keyId = string.Empty;
        if (string.IsNullOrEmpty(envelope))
        {
            return false;
        }

        var parts = envelope.Split('.');
        if (parts.Length != 4 || parts[0] != "v1" || parts[1].Length == 0)
        {
            return false;
        }

        keyId = parts[1];
        return true;
    }
}

/// <summary>
/// AES-256-GCM field encryption service. Ciphertext envelope:
/// <c>v1.&lt;keyId&gt;.&lt;nonce&gt;.&lt;ciphertext+tag&gt;</c> (base64url, no padding). The caller-supplied
/// context (for example record id + field name) is used as associated authenticated data, so
/// ciphertext copied to another field or record fails authentication. Unknown key ids, tampered
/// envelopes, wrong contexts and malformed key material fail closed with actionable errors that
/// never include plaintext or key bytes.
/// </summary>
public sealed class FieldEncryptionService : IFieldEncryption
{
    private const int KeySizeBytes = 32;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;

    private readonly Dictionary<string, byte[]> _keys;
    private readonly string _activeKeyId;

    public FieldEncryptionService(IOptions<FieldEncryptionOptions> options, ISecretResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(resolver);
        var configured = options.Value;

        _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        _activeKeyId = configured.ActiveKeyId?.Trim() ?? string.Empty;
        if (_activeKeyId.Length == 0)
        {
            return;
        }

        if (!IsValidKeyId(_activeKeyId))
        {
            throw new FieldEncryptionException(
                "encryption_configuration_invalid",
                "Encryption:ActiveKeyId must contain only letters, digits, '-' or '_' and be at most 64 characters.");
        }

        foreach (var (keyId, reference) in configured.Keys ?? new Dictionary<string, string>())
        {
            if (!IsValidKeyId(keyId))
            {
                throw new FieldEncryptionException(
                    "encryption_configuration_invalid",
                    "Encryption:Keys contains an invalid key id; use letters, digits, '-' or '_' (max 64 characters).");
            }

            if (string.IsNullOrWhiteSpace(reference))
            {
                throw new FieldEncryptionException(
                    "encryption_configuration_invalid",
                    $"Encryption:Keys:{keyId} must reference a secret (for example env:NAME or file:NAME).");
            }

            byte[] key;
            try
            {
                var secret = resolver.Resolve(reference).Reveal();
                key = Convert.FromBase64String(secret);
            }
            catch (Exception exception) when (exception is SecretResolutionException or FormatException)
            {
                throw new FieldEncryptionException(
                    "encryption_configuration_invalid",
                    $"Encryption key '{keyId}' could not be resolved to a base64 value from its secret reference.",
                    exception);
            }

            if (key.Length != KeySizeBytes)
            {
                throw new FieldEncryptionException(
                    "encryption_configuration_invalid",
                    $"Encryption key '{keyId}' must decode to exactly {KeySizeBytes} bytes (AES-256).");
            }

            _keys[keyId] = key;
        }

        if (!_keys.ContainsKey(_activeKeyId))
        {
            throw new FieldEncryptionException(
                "encryption_configuration_invalid",
                $"Encryption:ActiveKeyId '{_activeKeyId}' is not present in Encryption:Keys.");
        }
    }

    public bool IsConfigured => _activeKeyId.Length > 0;

    public string ActiveKeyId => _activeKeyId;

    public string Encrypt(string plaintext, string? context = null)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        EnsureConfigured();
        var key = _keys[_activeKeyId];
        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagSizeBytes];
        using (var aes = new AesGcm(key, TagSizeBytes))
        {
            aes.Encrypt(nonce, plaintextBytes, ciphertext, tag, BuildAssociatedData(context));
        }

        var payload = new byte[ciphertext.Length + TagSizeBytes];
        Buffer.BlockCopy(ciphertext, 0, payload, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, payload, ciphertext.Length, TagSizeBytes);
        return $"v1.{_activeKeyId}.{Base64UrlEncode(nonce)}.{Base64UrlEncode(payload)}";
    }

    public string Decrypt(string envelope, string? context = null)
    {
        if (!TryParse(envelope, out var keyId, out var nonce, out var payload))
        {
            throw new FieldEncryptionException("decryption_failed", "Encrypted field is malformed.");
        }

        if (!_keys.TryGetValue(keyId, out var key))
        {
            throw new FieldEncryptionException(
                "encryption_key_unknown",
                $"Encrypted field uses key id '{keyId}', which is not configured on this server.");
        }

        try
        {
            var ciphertext = new byte[payload.Length - TagSizeBytes];
            var tag = new byte[TagSizeBytes];
            Buffer.BlockCopy(payload, 0, ciphertext, 0, ciphertext.Length);
            Buffer.BlockCopy(payload, ciphertext.Length, tag, 0, TagSizeBytes);
            var plaintext = new byte[ciphertext.Length];
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, BuildAssociatedData(context));
            return Encoding.UTF8.GetString(plaintext);
        }
        catch (CryptographicException exception)
        {
            throw new FieldEncryptionException(
                "decryption_failed",
                "Encrypted field could not be authenticated; the key, context or ciphertext is invalid.",
                exception);
        }
    }

    public string ReEncrypt(string envelope, string? context = null)
    {
        EnsureConfigured();
        var plaintext = Decrypt(envelope, context);
        return Encrypt(plaintext, context);
    }

    private void EnsureConfigured()
    {
        if (!IsConfigured)
        {
            throw new FieldEncryptionException(
                "encryption_unavailable",
                "Field encryption is not configured; set Encryption:ActiveKeyId and Encryption:Keys.");
        }
    }

    private static bool TryParse(string? envelope, out string keyId, out byte[] nonce, out byte[] payload)
    {
        keyId = string.Empty;
        nonce = [];
        payload = [];
        if (string.IsNullOrEmpty(envelope))
        {
            return false;
        }

        var parts = envelope.Split('.');
        if (parts.Length != 4 || parts[0] != "v1" || !IsValidKeyId(parts[1]))
        {
            return false;
        }

        try
        {
            nonce = Base64UrlDecode(parts[2]);
            payload = Base64UrlDecode(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (nonce.Length != NonceSizeBytes || payload.Length < TagSizeBytes)
        {
            return false;
        }

        keyId = parts[1];
        return true;
    }

    private static byte[] BuildAssociatedData(string? context)
    {
        var text = "radplan.field.v1:" + (context ?? string.Empty);
        return Encoding.UTF8.GetBytes(text);
    }

    private static bool IsValidKeyId(string? keyId) =>
        !string.IsNullOrWhiteSpace(keyId)
        && keyId.Length <= 64
        && keyId.All(character => char.IsLetterOrDigit(character) || character is '-' or '_');

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded = (padded.Length % 4) switch
        {
            2 => padded + "==",
            3 => padded + "=",
            0 => padded,
            _ => throw new FormatException("Invalid base64url length."),
        };
        return Convert.FromBase64String(padded);
    }
}
