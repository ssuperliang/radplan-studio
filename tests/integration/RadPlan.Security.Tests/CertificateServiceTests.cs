using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using RadPlan.Security.Certificates;
using RadPlan.Security.Secrets;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class CertificateServiceTests : IDisposable
{
    private readonly List<string> _files = [];
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "radplan-certs-" + Guid.NewGuid().ToString("N"));

    public CertificateServiceTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public void Loads_valid_pfx_with_password_from_secret_reference()
    {
        var password = "pfx-test-password-123";
        var path = WritePfx(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(90), password);
        var provider = new TestTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateService(path, "b64:" + password, provider);

        using var certificate = service.LoadCertificate();
        Assert.True(certificate.HasPrivateKey);
        var health = service.Check(certificate);

        Assert.Contains("CN=radplan-test", health.Subject, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(health.Thumbprint));
        Assert.True(health.HasPrivateKey);
        Assert.InRange(health.DaysUntilExpiry, 88, 90);
        Assert.False(health.ExpiresSoon);
    }

    [Fact]
    public void Rejects_expired_certificate_and_reports_expiring_soon()
    {
        var path = WritePfx(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(5), password: null);
        var provider = new TestTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateService(path, passwordReference: null, provider, warningDays: 30);

        using var certificate = service.LoadCertificate();
        var health = service.Check(certificate);
        Assert.True(health.ExpiresSoon);
        Assert.InRange(health.DaysUntilExpiry, 3, 5);

        var future = new TestTimeProvider(DateTimeOffset.UtcNow.AddDays(10));
        var expiredService = CreateService(path, passwordReference: null, future);
        var error = Assert.Throws<CertificateException>(() => expiredService.LoadCertificate());
        Assert.Equal("certificate_expired", error.Code);
        Assert.DoesNotContain("password", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Fails_closed_for_missing_file_unavailable_password_and_unconfigured_certificate()
    {
        var provider = new TestTimeProvider(DateTimeOffset.UtcNow);
        var missingFile = CreateService(Path.Combine(_directory, "missing.pfx"), passwordReference: null, provider);
        Assert.Equal("certificate_load_failed", Assert.Throws<CertificateException>(() => missingFile.LoadCertificate()).Code);

        var path = WritePfx(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), password: "right-password");
        var missingPassword = CreateService(path, passwordReference: "missing-secret-reference", provider);
        Assert.Equal("certificate_password_unavailable", Assert.Throws<CertificateException>(() => missingPassword.LoadCertificate()).Code);

        var wrongPassword = CreateService(path, passwordReference: "b64:wrong-password", provider);
        Assert.Equal("certificate_load_failed", Assert.Throws<CertificateException>(() => wrongPassword.LoadCertificate()).Code);

        var unconfigured = CreateService(string.Empty, passwordReference: null, provider);
        Assert.Equal("certificate_not_configured", Assert.Throws<CertificateException>(() => unconfigured.LoadCertificate()).Code);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // best effort cleanup
        }
    }

    private string WritePfx(DateTimeOffset notBefore, DateTimeOffset notAfter, string? password)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=radplan-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        using var certificate = request.CreateSelfSigned(notBefore, notAfter);
        var bytes = password is null
            ? certificate.Export(X509ContentType.Pfx)
            : certificate.Export(X509ContentType.Pfx, password);
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".pfx");
        File.WriteAllBytes(path, bytes);
        _files.Add(path);
        return path;
    }

    private static CertificateService CreateService(
        string file,
        string? passwordReference,
        TimeProvider timeProvider,
        int warningDays = 30) =>
        new(
            Options.Create(new CertificateOptions
            {
                CertificateFile = file,
                PasswordReference = passwordReference,
                ExpiryWarningDays = warningDays,
            }),
            new DictionarySecretResolver(),
            timeProvider);
}

internal sealed class TestTimeProvider : TimeProvider
{
    public TestTimeProvider(DateTimeOffset now) => Now = now;

    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now;
}
