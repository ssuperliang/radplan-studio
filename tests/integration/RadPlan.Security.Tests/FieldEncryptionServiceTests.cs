using Microsoft.Extensions.Options;
using RadPlan.Security.Encryption;
using RadPlan.Security.Secrets;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class FieldEncryptionServiceTests
{
    private const string Key1 = "k1";
    private const string Key2 = "k2";

    private static string GenerateKeyBase64(byte fill = 0x11) => Convert.ToBase64String(Enumerable.Repeat(fill, 32).ToArray());

    [Fact]
    public void Encrypts_and_decrypts_with_aes_gcm_using_context_binding()
    {
        var service = CreateService(Key1, new() { [Key1] = "b64:" + GenerateKeyBase64() });
        var plaintext = "Patient^Doe^Jane|MRN-12345";
        const string context = "patient:4b1b6b8e:name";

        var envelope = service.Encrypt(plaintext, context);

        Assert.DoesNotContain(plaintext, envelope, StringComparison.Ordinal);
        Assert.True(IFieldEncryption.TryGetKeyId(envelope, out var keyId));
        Assert.Equal(Key1, keyId);
        Assert.Equal(plaintext, service.Decrypt(envelope, context));

        var wrongContext = Assert.Throws<FieldEncryptionException>(() => service.Decrypt(envelope, "patient:other:name"));
        Assert.Equal("decryption_failed", wrongContext.Code);
        var noContext = Assert.Throws<FieldEncryptionException>(() => service.Decrypt(envelope));
        Assert.Equal("decryption_failed", noContext.Code);
    }

    [Fact]
    public void Tampered_or_malformed_envelopes_fail_decryption()
    {
        var service = CreateService(Key1, new() { [Key1] = "b64:" + GenerateKeyBase64() });
        var envelope = service.Encrypt("clinical note", "note:1");
        var parts = envelope.Split('.');
        var last = parts[3];
        var tampered = $"{parts[0]}.{parts[1]}.{parts[2]}.{(last[0] == 'A' ? 'B' : 'A')}{last[1..]}";

        var tamperedError = Assert.Throws<FieldEncryptionException>(() => service.Decrypt(tampered, "note:1"));
        Assert.Equal("decryption_failed", tamperedError.Code);

        foreach (var malformed in new[] { "", "v1.only", "v2.k1.abc.def", "v1.k1.!!!.!!!", "v1.k1.AAAA.AAAA" })
        {
            var error = Assert.Throws<FieldEncryptionException>(() => service.Decrypt(malformed));
            Assert.Equal("decryption_failed", error.Code);
        }

        Assert.False(IFieldEncryption.TryGetKeyId("not-an-envelope", out _));
    }

    [Fact]
    public void Unknown_key_ids_fail_closed()
    {
        var encryptor = CreateService(Key1, new() { [Key1] = "b64:" + GenerateKeyBase64() });
        var envelope = encryptor.Encrypt("secret", "ctx");
        var otherService = CreateService(Key2, new() { [Key2] = "b64:" + GenerateKeyBase64(0x22) });

        var error = Assert.Throws<FieldEncryptionException>(() => otherService.Decrypt(envelope, "ctx"));
        Assert.Equal("encryption_key_unknown", error.Code);
    }

    [Fact]
    public void ReEncrypt_rotates_to_active_key_while_old_key_decrypts_legacy_ciphertext()
    {
        var oldService = CreateService(Key1, new() { [Key1] = "b64:" + GenerateKeyBase64() });
        var legacy = oldService.Encrypt("legacy value", "field:1");
        var rotatedService = CreateService(Key2, new() { [Key1] = "b64:" + GenerateKeyBase64(), [Key2] = "b64:" + GenerateKeyBase64(0x33) });

        Assert.Equal("legacy value", rotatedService.Decrypt(legacy, "field:1"));
        var rotated = rotatedService.ReEncrypt(legacy, "field:1");

        Assert.NotEqual(legacy, rotated);
        Assert.True(IFieldEncryption.TryGetKeyId(rotated, out var keyId));
        Assert.Equal(Key2, keyId);
        Assert.Equal("legacy value", rotatedService.Decrypt(rotated, "field:1"));
        Assert.Throws<FieldEncryptionException>(() => rotatedService.Decrypt(rotated, "field:2"));
    }

    [Fact]
    public void Invalid_or_missing_configuration_fails_closed()
    {
        var unconfigured = CreateService(string.Empty, new());
        Assert.False(unconfigured.IsConfigured);
        var unavailable = Assert.Throws<FieldEncryptionException>(() => unconfigured.Encrypt("x"));
        Assert.Equal("encryption_unavailable", unavailable.Code);
        Assert.Throws<FieldEncryptionException>(() => unconfigured.Decrypt("v1.k1.abc.def"));

        var wrongLength = Assert.Throws<FieldEncryptionException>(() => CreateService(Key1, new() { [Key1] = "b64:" + Convert.ToBase64String(new byte[16]) }));
        Assert.Equal("encryption_configuration_invalid", wrongLength.Code);

        var notBase64 = Assert.Throws<FieldEncryptionException>(() => CreateService(Key1, new() { [Key1] = "not-base64!!" }));
        Assert.Equal("encryption_configuration_invalid", notBase64.Code);

        var missingActive = Assert.Throws<FieldEncryptionException>(() => CreateService(Key1, new() { [Key2] = "b64:" + GenerateKeyBase64() }));
        Assert.Equal("encryption_configuration_invalid", missingActive.Code);

        var missingSecret = Assert.Throws<FieldEncryptionException>(() => CreateService(Key1, new() { [Key1] = "missing-reference" }));
        Assert.Equal("encryption_configuration_invalid", missingSecret.Code);
    }

    private static FieldEncryptionService CreateService(string activeKeyId, Dictionary<string, string> keys) =>
        new(
            Options.Create(new FieldEncryptionOptions { ActiveKeyId = activeKeyId, Keys = keys }),
            new DictionarySecretResolver());
}

internal sealed class DictionarySecretResolver : ISecretResolver
{
    public SecretValue Resolve(string reference)
    {
        if (reference.StartsWith("b64:", StringComparison.Ordinal))
        {
            return new SecretValue(reference[4..]);
        }

        throw new SecretResolutionException("secret_not_found", $"Test secret reference '{reference}' is not available.");
    }
}
