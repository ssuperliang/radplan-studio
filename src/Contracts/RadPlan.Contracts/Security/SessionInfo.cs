namespace RadPlan.Contracts.Security;

/// <summary>
/// Authenticated session identity for the current user. <see cref="Permissions"/> is the
/// server-evaluated effective permission list (T1.3.4) that the UI permission gate consumes, so
/// UI and API branch on the same server-issued decisions rather than duplicating role rules.
/// </summary>
public sealed record SessionInfo(
    string UserId,
    string Issuer,
    string Subject,
    string DisplayName,
    IReadOnlyList<string> Roles,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<string> Permissions);
