using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using RadPlan.Security.Secrets;

namespace RadPlan.Security.Certificates;

/// <summary>Certificate configuration; the PFX password is a secret reference, never a literal.</summary>
public sealed class CertificateOptions
{
    public const string SectionName = "Certificates";

    /// <summary>Path to the certificate file (PFX/PKCS#12). Empty disables certificate loading.</summary>
    public string CertificateFile { get; set; } = string.Empty;

    /// <summary>Optional secret reference for the PFX password (for example <c>env:TLS_CERT_PASSWORD</c>).</summary>
    public string? PasswordReference { get; set; }

    /// <summary>Warn when the certificate expires within this many days (0–365).</summary>
    public int ExpiryWarningDays { get; set; } = 30;
}

/// <summary>Health summary for a loaded certificate.</summary>
public sealed record CertificateHealth(
    string Subject,
    string Thumbprint,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    bool HasPrivateKey,
    int DaysUntilExpiry,
    bool ExpiresSoon);

/// <summary>Failure to load or validate a certificate; <see cref="Code"/> is stable and safe to expose.</summary>
public sealed class CertificateException : Exception
{
    public CertificateException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Loads server/TLS certificates and reports expiry and private-key readiness.</summary>
public interface ICertificateService
{
    /// <summary>Loads the configured certificate, failing closed when missing, unreadable, without private key or expired.</summary>
    X509Certificate2 LoadCertificate();

    /// <summary>Evaluates expiry and private-key state for a loaded certificate against the configured warning window.</summary>
    CertificateHealth Check(X509Certificate2 certificate);
}

/// <summary>
/// Loads a PFX/PKCS#12 certificate whose password comes from the secret resolver and validates
/// private-key presence and expiry. Expired certificates fail closed; certificates inside the
/// warning window load but report <c>ExpiresSoon</c>. Error messages never include passwords.
/// </summary>
public sealed class CertificateService : ICertificateService
{
    private readonly CertificateOptions _options;
    private readonly ISecretResolver _resolver;
    private readonly TimeProvider _timeProvider;

    public CertificateService(
        IOptions<CertificateOptions> options,
        ISecretResolver resolver,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        if (_options.ExpiryWarningDays is < 0 or > 365)
        {
            throw new CertificateException(
                "certificate_configuration_invalid",
                "Certificates:ExpiryWarningDays must be between 0 and 365.");
        }
    }

    public X509Certificate2 LoadCertificate()
    {
        if (string.IsNullOrWhiteSpace(_options.CertificateFile))
        {
            throw new CertificateException(
                "certificate_not_configured",
                "Certificates:CertificateFile is not configured; certificate loading is unavailable.");
        }

        var path = _options.CertificateFile.Trim();
        if (!File.Exists(path))
        {
            throw new CertificateException(
                "certificate_load_failed",
                "The configured certificate file does not exist or is not readable.");
        }

        string? password = null;
        if (!string.IsNullOrWhiteSpace(_options.PasswordReference))
        {
            try
            {
                password = _resolver.Resolve(_options.PasswordReference).Reveal();
            }
            catch (SecretResolutionException exception)
            {
                throw new CertificateException(
                    "certificate_password_unavailable",
                    "The certificate password secret could not be resolved; check Certificates:PasswordReference.",
                    exception);
            }
        }

        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12FromFile(
                path,
                password,
                X509KeyStorageFlags.EphemeralKeySet);
        }
        catch (CryptographicException exception)
        {
            throw new CertificateException(
                "certificate_load_failed",
                "The certificate file could not be loaded; verify the PFX format and password reference.",
                exception);
        }

        var health = Check(certificate);
        if (!health.HasPrivateKey)
        {
            certificate.Dispose();
            throw new CertificateException(
                "certificate_private_key_missing",
                "The configured certificate does not include a private key.");
        }

        if (health.DaysUntilExpiry < 0 || health.NotAfter <= _timeProvider.GetUtcNow())
        {
            certificate.Dispose();
            throw new CertificateException(
                "certificate_expired",
                "The configured certificate has expired; replace it before starting the service.");
        }

        return certificate;
    }

    public CertificateHealth Check(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var now = _timeProvider.GetUtcNow();
        var notBefore = new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero);
        var notAfter = new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        var daysUntilExpiry = (int)Math.Floor((notAfter - now).TotalDays);
        return new CertificateHealth(
            certificate.Subject,
            certificate.Thumbprint,
            notBefore,
            notAfter,
            certificate.HasPrivateKey,
            daysUntilExpiry,
            daysUntilExpiry <= _options.ExpiryWarningDays);
    }
}
