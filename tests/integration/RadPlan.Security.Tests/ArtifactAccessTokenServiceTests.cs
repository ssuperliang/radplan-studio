using Microsoft.Extensions.Options;
using RadPlan.Contracts.Artifacts;
using RadPlan.Security.Artifacts;
using RadPlan.Security.Identity;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class ArtifactAccessTokenServiceTests
{
    private const string SigningKey = "b64:" + "artifact-access-test-signing-key-0123456789";
    private static readonly string ArtifactHash = new('a', 64);

    [Fact]
    public void Issues_user_and_object_scoped_tokens_and_validates_them()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock, lifetimeSeconds: 60);
        var user = Account();

        var grant = service.Issue(user, ArtifactHash.ToUpperInvariant());
        Assert.Equal(ArtifactHash, grant.Sha256);
        Assert.Equal(clock.Now.AddSeconds(60), grant.ExpiresAt);
        Assert.DoesNotContain(SigningKey, grant.Token, StringComparison.Ordinal);

        var decision = service.Validate(grant.Token, ArtifactHash, user.UserId);
        Assert.True(decision.Allowed);
        Assert.Equal(ArtifactAccessValidation.Valid, decision.Reason);
        Assert.Equal(grant.ExpiresAt, decision.ExpiresAt);

        clock.Now = clock.Now.AddSeconds(59);
        Assert.True(service.Validate(grant.Token, ArtifactHash, user.UserId).Allowed);
        clock.Now = clock.Now.AddSeconds(2);
        var expired = service.Validate(grant.Token, ArtifactHash, user.UserId);
        Assert.False(expired.Allowed);
        Assert.Equal(ArtifactAccessValidation.Expired, expired.Reason);
    }

    [Fact]
    public void Rejects_tokens_for_other_users_artifacts_and_tampered_tokens()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var user = Account();
        var grant = service.Issue(user, ArtifactHash);

        Assert.Equal(ArtifactAccessValidation.SubjectMismatch, service.Validate(grant.Token, ArtifactHash, Guid.NewGuid()).Reason);
        Assert.Equal(ArtifactAccessValidation.ArtifactMismatch, service.Validate(grant.Token, new string('b', 64), user.UserId).Reason);
        Assert.Equal(ArtifactAccessValidation.TokenMissing, service.Validate(null, ArtifactHash, user.UserId).Reason);
        Assert.Equal(ArtifactAccessValidation.Malformed, service.Validate("not-a-token", ArtifactHash, user.UserId).Reason);

        var parts = grant.Token.Split('.');
        var last = parts[2];
        var tampered = $"{parts[0]}.{parts[1]}.{(last[0] == 'A' ? 'B' : 'A')}{last[1..]}";
        Assert.Equal(ArtifactAccessValidation.InvalidSignature, service.Validate(tampered, ArtifactHash, user.UserId).Reason);
        Assert.Equal(ArtifactAccessValidation.InvalidSignature, service.Validate(parts[0] + "." + parts[1] + "x." + parts[2], ArtifactHash, user.UserId).Reason);
    }

    [Fact]
    public void Fails_closed_when_signing_key_is_missing_or_too_short()
    {
        var clock = new TestTimeProvider(DateTimeOffset.UtcNow);
        var missing = new ArtifactAccessTokenService(
            Options.Create(new ArtifactAccessOptions { SigningKeyReference = "missing-key", TokenLifetimeSeconds = 60 }),
            new DictionarySecretResolver(),
            clock);
        var missingError = Assert.Throws<ArtifactAccessException>(() => missing.Issue(Account(), ArtifactHash));
        Assert.Equal("artifact_access_unavailable", missingError.Code);

        var tooShort = new ArtifactAccessTokenService(
            Options.Create(new ArtifactAccessOptions { SigningKeyReference = "b64:short", TokenLifetimeSeconds = 60 }),
            new DictionarySecretResolver(),
            clock);
        var shortError = Assert.Throws<ArtifactAccessException>(() => tooShort.Issue(Account(), ArtifactHash));
        Assert.Equal("artifact_access_unavailable", shortError.Code);

        var invalidLifetime = Assert.Throws<ArtifactAccessException>(() => CreateService(clock, lifetimeSeconds: 0));
        Assert.Equal("artifact_access_unavailable", invalidLifetime.Code);
    }

    [Fact]
    public void Rejects_invalid_hashes_inactive_users_and_inactive_tokens()
    {
        var clock = new TestTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateService(clock);

        Assert.Throws<ArgumentException>(() => service.Issue(Account(), "not-a-hash"));
        var inactive = Assert.Throws<ArtifactAccessException>(() => service.Issue(Account(active: false), ArtifactHash));
        Assert.Equal("artifact_access_denied", inactive.Code);
    }

    private static ArtifactAccessTokenService CreateService(TestTimeProvider clock, int lifetimeSeconds = 60) =>
        new(
            Options.Create(new ArtifactAccessOptions { SigningKeyReference = SigningKey, TokenLifetimeSeconds = lifetimeSeconds }),
            new DictionarySecretResolver(),
            clock);

    private static UserAccount Account(bool active = true) =>
        new(Guid.NewGuid(), "https://issuer.test", "subject", "Test User", ["planner"], active);
}
