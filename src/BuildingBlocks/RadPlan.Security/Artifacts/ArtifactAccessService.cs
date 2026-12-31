using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RadPlan.Contracts.Artifacts;
using RadPlan.Security.Identity;
using RadPlan.Security.Secrets;

namespace RadPlan.Security.Artifacts;

/// <summary>Configuration for short-lived artifact access tokens; the signing key is a secret reference.</summary>
public sealed class ArtifactAccessOptions
{
    public const string SectionName = "ArtifactAccess";

    /// <summary>Secret reference holding the HMAC signing key (minimum 32 bytes/characters).</summary>
    public string SigningKeyReference { get; set; } = "env:RADPLAN_ARTIFACT_ACCESS_KEY";

    /// <summary>Token lifetime in seconds (1–300); defaults to 60 seconds.</summary>
    public int TokenLifetimeSeconds { get; set; } = 60;
}

/// <summary>Failure to issue or verify artifact access tokens; <see cref="Code"/> is stable and safe to expose.</summary>
public sealed class ArtifactAccessException : Exception
{
    public ArtifactAccessException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Stable outcomes of artifact access token validation.</summary>
public static class ArtifactAccessValidation
{
    public const string Valid = "valid";
    public const string TokenMissing = "token_missing";
    public const string Malformed = "malformed";
    public const string InvalidSignature = "invalid_signature";
    public const string Expired = "expired";
    public const string SubjectMismatch = "subject_mismatch";
    public const string ArtifactMismatch = "artifact_mismatch";
}

public sealed record ArtifactAccessDecision(bool Allowed, string Reason, DateTimeOffset? ExpiresAt);

/// <summary>Issues and verifies short-lived artifact access tokens bound to one user and one artifact hash.</summary>
public interface IArtifactAccessTokenService
{
    ArtifactAccessGrant Issue(UserAccount user, string sha256);

    ArtifactAccessDecision Validate(string? token, string sha256, Guid expectedUserId);
}

/// <summary>
/// Issues short-lived HMAC-SHA256 tokens scoped to the authenticated user and artifact content hash.
/// A token is only valid together with the issuing user's authenticated session (or any caller
/// proving the same user id) and only for the exact artifact hash it names; tokens expire after
/// <see cref="ArtifactAccessOptions.TokenLifetimeSeconds"/>. Signing keys are resolved from the
/// secret resolver and must be at least 32 bytes; missing keys fail closed.
/// </summary>
public sealed class ArtifactAccessTokenService : IArtifactAccessTokenService
{
    private readonly ArtifactAccessOptions _options;
    private readonly ISecretResolver _resolver;
    private readonly TimeProvider _timeProvider;
    private readonly object _keyLock = new();
    private byte[]? _signingKey;

    public ArtifactAccessTokenService(
        IOptions<ArtifactAccessOptions> options,
        ISecretResolver resolver,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        if (_options.TokenLifetimeSeconds is < 1 or > 300)
        {
            throw new ArtifactAccessException(
                "artifact_access_unavailable",
                "ArtifactAccess:TokenLifetimeSeconds must be between 1 and 300 seconds.");
        }
    }

    public ArtifactAccessGrant Issue(UserAccount user, string sha256)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user.UserId == Guid.Empty)
        {
            throw new ArgumentException("A persisted user identifier is required to issue an artifact access token.", nameof(user));
        }

        var hash = NormalizeSha256(sha256);
        EnsureUserActive(user);
        var now = _timeProvider.GetUtcNow();
        var expiresAt = now.AddSeconds(_options.TokenLifetimeSeconds);
        var payload = new TokenPayload(
            user.UserId.ToString("D"),
            hash,
            expiresAt.ToUnixTimeSeconds(),
            Guid.NewGuid().ToString("N"));
        var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var payloadPart = Base64UrlEncode(payloadBytes);
        var signingInput = "v1." + payloadPart;
        using var hmac = new HMACSHA256(GetSigningKey());
        var signaturePart = Base64UrlEncode(hmac.ComputeHash(Encoding.ASCII.GetBytes(signingInput)));
        return new ArtifactAccessGrant("v1." + payloadPart + "." + signaturePart, hash, expiresAt);
    }

    public ArtifactAccessDecision Validate(string? token, string sha256, Guid expectedUserId)
    {
        var hash = NormalizeSha256(sha256);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new ArtifactAccessDecision(false, ArtifactAccessValidation.TokenMissing, null);
        }

        var parts = token.Trim().Split('.');
        if (parts.Length != 3 || parts[0] != "v1")
        {
            return new ArtifactAccessDecision(false, ArtifactAccessValidation.Malformed, null);
        }

        byte[] suppliedSignature;
        TokenPayload? payload;
        try
        {
            suppliedSignature = Base64UrlDecode(parts[2]);
            var signingInput = "v1." + parts[1];
            using var hmac = new HMACSHA256(GetSigningKey());
            var expectedSignature = hmac.ComputeHash(Encoding.ASCII.GetBytes(signingInput));
            if (suppliedSignature.Length != expectedSignature.Length
                || !CryptographicOperations.FixedTimeEquals(suppliedSignature, expectedSignature))
            {
                return new ArtifactAccessDecision(false, ArtifactAccessValidation.InvalidSignature, null);
            }

            payload = JsonSerializer.Deserialize<TokenPayload>(Base64UrlDecode(parts[1]));
        }
        catch (Exception exception) when (exception is FormatException or JsonException or ArgumentException)
        {
            return new ArtifactAccessDecision(false, ArtifactAccessValidation.Malformed, null);
        }

        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Subject)
            || string.IsNullOrWhiteSpace(payload.Sha256)
            || payload.Expires <= 0)
        {
            return new ArtifactAccessDecision(false, ArtifactAccessValidation.Malformed, null);
        }

        if (!Guid.TryParse(payload.Subject, out var subject))
        {
            return new ArtifactAccessDecision(false, ArtifactAccessValidation.Malformed, null);
        }

        if (!Guid.TryParse(expectedUserId.ToString("D"), out _) || subject != expectedUserId)
        {
            return new ArtifactAccessDecision(false, ArtifactAccessValidation.SubjectMismatch, null);
        }

        if (!string.Equals(payload.Sha256, hash, StringComparison.Ordinal))
        {
            return new ArtifactAccessDecision(false, ArtifactAccessValidation.ArtifactMismatch, null);
        }

        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(payload.Expires);
        if (expiresAt <= _timeProvider.GetUtcNow())
        {
            return new ArtifactAccessDecision(false, ArtifactAccessValidation.Expired, expiresAt);
        }

        return new ArtifactAccessDecision(true, ArtifactAccessValidation.Valid, expiresAt);
    }

    private static void EnsureUserActive(UserAccount user)
    {
        if (!user.IsActive)
        {
            throw new ArtifactAccessException(
                "artifact_access_denied",
                "Inactive users cannot obtain artifact access tokens.");
        }
    }

    private byte[] GetSigningKey()
    {
        if (_signingKey is not null)
        {
            return _signingKey;
        }

        lock (_keyLock)
        {
            if (_signingKey is not null)
            {
                return _signingKey;
            }

            if (string.IsNullOrWhiteSpace(_options.SigningKeyReference))
            {
                throw new ArtifactAccessException(
                    "artifact_access_unavailable",
                    "ArtifactAccess:SigningKeyReference is not configured.");
            }

            try
            {
                var secret = _resolver.Resolve(_options.SigningKeyReference).Reveal();
                var key = Encoding.UTF8.GetBytes(secret);
                if (key.Length < 32)
                {
                    throw new ArtifactAccessException(
                        "artifact_access_unavailable",
                        "The artifact access signing key must be at least 32 bytes.");
                }

                _signingKey = key;
                return key;
            }
            catch (SecretResolutionException exception)
            {
                throw new ArtifactAccessException(
                    "artifact_access_unavailable",
                    "The artifact access signing key is not available; configure ArtifactAccess:SigningKeyReference.",
                    exception);
            }
        }
    }

    public static string NormalizeSha256(string? sha256)
    {
        var candidate = sha256?.Trim().ToLowerInvariant();
        if (candidate is null || candidate.Length != 64 || !candidate.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Artifact hash must be 64 hexadecimal characters.", nameof(sha256));
        }

        return candidate;
    }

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

    private sealed record TokenPayload(string Subject, string Sha256, long Expires, string TokenId);
}
