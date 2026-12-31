namespace RadPlan.Security.Identity;

/// <summary>Provisioned, active user account derived from a validated external identity.</summary>
public sealed record UserAccount(
    Guid UserId,
    string Issuer,
    string Subject,
    string DisplayName,
    IReadOnlyList<string> Roles,
    bool IsActive);

/// <summary>Result of ensuring a user exists; <see cref="Account"/> is null when the account is disabled.</summary>
public sealed record UserProvisionResult(UserAccount? Account, string? RejectionReason);
