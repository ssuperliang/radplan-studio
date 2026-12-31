using RadPlan.Contracts.Security;
using RadPlan.Security.Identity;

namespace RadPlan.Security.Authorization;

/// <summary>Stable reason codes attached to authorization decisions.</summary>
public static class AuthorizationReasons
{
    public const string Role = "role";
    public const string ScopeGrant = "scope_grant";
    public const string UserInactive = "user_inactive";
    public const string UnknownPermission = "unknown_permission";
    public const string PermissionNotGranted = "permission_not_granted";
    public const string ScopeMismatch = "scope_mismatch";
    public const string ScopeUnavailable = "scope_unavailable";
}

/// <summary>Result of an authorization check: allowed or denied with a stable reason code.</summary>
public sealed record AuthorizationDecision(bool Allowed, string Permission, string Reason)
{
    public static AuthorizationDecision Allow(string permission, string reason) => new(true, permission, reason);

    public static AuthorizationDecision Deny(string permission, string reason) => new(false, permission, reason);
}

/// <summary>Contextual authorization: evaluates global role permissions and scoped grants.</summary>
public interface IClinicalAuthorization
{
    /// <summary>
    /// Returns whether <paramref name="user"/> may exercise <paramref name="permission"/>. A role
    /// grant allows the action everywhere; otherwise a matching grant in
    /// <c>platform.user_scopes</c> for the supplied <paramref name="scope"/> allows it. Unknown
    /// permissions and inactive users fail closed.
    /// </summary>
    Task<AuthorizationDecision> AuthorizeAsync(
        UserAccount user,
        string permission,
        AuthorizationScope? scope = null,
        CancellationToken cancellationToken = default);
}
