using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Security;
using RadPlan.Persistence;
using RadPlan.Security.Identity;

namespace RadPlan.Security.Authorization;

/// <summary>
/// Evaluates role permissions from <see cref="RolePermissionCatalog"/> and additive scoped grants
/// from <c>platform.user_scopes</c>. Role grants apply globally; scope grants apply only when the
/// requested <see cref="AuthorizationScope"/> matches the grant's scope type and identifier. The
/// database is only consulted when no role grants the permission, and persistence being
/// unconfigured denies scoped fallbacks rather than throwing or allowing.
/// </summary>
public sealed class ClinicalAuthorization : IClinicalAuthorization
{
    private readonly IServiceProvider _services;

    public ClinicalAuthorization(IServiceProvider services) => _services = services;

    public async Task<AuthorizationDecision> AuthorizeAsync(
        UserAccount user,
        string permission,
        AuthorizationScope? scope = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var key = permission?.Trim() ?? string.Empty;

        if (!user.IsActive)
        {
            return AuthorizationDecision.Deny(key, AuthorizationReasons.UserInactive);
        }

        if (!PermissionCatalog.TryGet(key, out _))
        {
            return AuthorizationDecision.Deny(key, AuthorizationReasons.UnknownPermission);
        }

        if (RolePermissionCatalog.RolesGrant(user.Roles, key))
        {
            return AuthorizationDecision.Allow(key, AuthorizationReasons.Role);
        }

        if (scope is null || scope.IsEmpty)
        {
            return AuthorizationDecision.Deny(key, AuthorizationReasons.PermissionNotGranted);
        }

        var factory = _services.GetService<IDbContextFactory<RadPlanDbContext>>();
        if (factory is null)
        {
            return AuthorizationDecision.Deny(key, AuthorizationReasons.ScopeUnavailable);
        }

        await using var context = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var grants = await context.UserScopes
            .Where(grant => grant.UserId == user.UserId && grant.Permission == key)
            .Select(grant => new { grant.ScopeType, grant.ScopeId })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (grants.Count == 0)
        {
            return AuthorizationDecision.Deny(key, AuthorizationReasons.PermissionNotGranted);
        }

        var matches = grants.Any(grant =>
            (string.Equals(grant.ScopeType, AuthorizationScopeTypes.Site, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(scope.SiteId)
                && string.Equals(grant.ScopeId, scope.SiteId.Trim(), StringComparison.Ordinal))
            || (string.Equals(grant.ScopeType, AuthorizationScopeTypes.Patient, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(scope.PatientId)
                && string.Equals(grant.ScopeId, scope.PatientId.Trim(), StringComparison.Ordinal))
            || (string.Equals(grant.ScopeType, AuthorizationScopeTypes.Course, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(scope.CourseId)
                && string.Equals(grant.ScopeId, scope.CourseId.Trim(), StringComparison.Ordinal)));

        return matches
            ? AuthorizationDecision.Allow(key, AuthorizationReasons.ScopeGrant)
            : AuthorizationDecision.Deny(key, AuthorizationReasons.ScopeMismatch);
    }
}
