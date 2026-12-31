using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RadPlan.Contracts.Security;
using RadPlan.Persistence;
using RadPlan.Security.Authentication;

namespace RadPlan.Security.Identity;

public interface IUserProvisioner
{
    /// <summary>Creates or updates the local user from validated token claims; returns a rejection when the account is disabled.</summary>
    Task<UserProvisionResult> EnsureUserAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default);
}

/// <summary>
/// Just-in-time user provisioning keyed by <c>(issuer, subject)</c>. Known role claims are mapped to
/// the stable role catalog; unknown roles are ignored (fail closed). Disabled accounts are never
/// admitted. Identity claims are updated from the token on each authenticated request.
/// </summary>
public sealed class UserProvisioner : IUserProvisioner
{
    private readonly IServiceProvider _services;
    private readonly IOptions<RadPlanAuthenticationOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<UserProvisioner> _logger;

    public UserProvisioner(
        IServiceProvider services,
        IOptions<RadPlanAuthenticationOptions> options,
        TimeProvider timeProvider,
        ILogger<UserProvisioner> logger)
    {
        _services = services;
        _options = options.Value is null ? throw new ArgumentNullException(nameof(options)) : options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<UserProvisionResult> EnsureUserAsync(ClaimsPrincipal principal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var issuer = principal.FindFirst("iss")?.Value?.Trim();
        var subject = principal.FindFirst("sub")?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(subject))
        {
            return new UserProvisionResult(null, "missing_identity");
        }

        var displayName = principal.FindFirst("name")?.Value
            ?? principal.FindFirst("preferred_username")?.Value
            ?? principal.FindFirst("email")?.Value
            ?? subject;
        displayName = displayName.Trim();
        if (displayName.Length > 256)
        {
            displayName = displayName[..256];
        }

        var roles = principal.FindAll(_options.Value.RoleClaimType)
            .Select(claim => claim.Value)
            .Select(value => RadPlanRoleKeys.TryNormalize(value, out var role) ? role : null)
            .Where(role => role is not null)
            .Select(role => role!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(role => role, StringComparer.Ordinal)
            .ToList();

        var factory = _services.GetService<IDbContextFactory<RadPlanDbContext>>();
        if (factory is null)
        {
            throw new InvalidOperationException(
                "Persistence is not configured. Set Persistence:ConnectionString before admitting authenticated users.");
        }

        await using var context = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = _timeProvider.GetUtcNow();
        var user = await context.Users
            .Include(item => item.Roles)
            .FirstOrDefaultAsync(item => item.Issuer == issuer && item.Subject == subject, cancellationToken)
            .ConfigureAwait(false);

        if (user is null)
        {
            user = new UserRecord
            {
                UserId = Guid.NewGuid(),
                Issuer = issuer,
                Subject = subject,
                DisplayName = displayName,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
                LastSeenAt = now,
                Roles = roles.Select(role => new UserRoleRecord { Role = role }).ToList(),
            };
            context.Users.Add(user);
        }
        else
        {
            if (!user.IsActive)
            {
                _logger.LogWarning("Rejected authentication for disabled user {UserId}", user.UserId);
                return new UserProvisionResult(null, "user_disabled");
            }

            user.DisplayName = displayName;
            user.UpdatedAt = now;
            user.LastSeenAt = now;
            var currentRoles = user.Roles.Select(role => role.Role).OrderBy(role => role, StringComparer.Ordinal).ToList();
            if (!currentRoles.SequenceEqual(roles, StringComparer.Ordinal))
            {
                context.UserRoles.RemoveRange(user.Roles);
                user.Roles = roles.Select(role => new UserRoleRecord { UserId = user.UserId, Role = role }).ToList();
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var account = new UserAccount(
            user.UserId,
            user.Issuer,
            user.Subject,
            user.DisplayName,
            user.Roles.Select(role => role.Role).OrderBy(role => role, StringComparer.Ordinal).ToList(),
            user.IsActive);
        return new UserProvisionResult(account, null);
    }
}
