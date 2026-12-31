using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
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
/// admitted. Identity claims are updated from the token on each authenticated request, but the
/// account is only written when something actually changed: <c>last_seen_at</c> is persisted at
/// most once per <see cref="LastSeenWriteInterval"/> so routine API traffic does not cause a row
/// update (and its lock) on every request. Concurrent first requests for the same identity are
/// safe: if another request provisioned the account between our read and insert, the unique
/// <c>(issuer, subject)</c> violation is caught and the account is reloaded and updated.
/// Review fix: user/role rows and their audit event (UserProvisioned / UserUpdated, including the
/// role changes carried in the payload) are committed in one PostgreSQL transaction via
/// <see cref="IAuditTrail.AppendAsync(AuditEventDraft, RadPlan.Persistence.RadPlanDbContext)"/> —
/// a failing audit append rolls the provisioning back, so the trail can never fall behind the
/// user store.
/// </summary>
public sealed class UserProvisioner : IUserProvisioner
{
    /// <summary>Minimum interval between persisted <c>last_seen_at</c> updates for a user.</summary>
    public static readonly TimeSpan LastSeenWriteInterval = TimeSpan.FromMinutes(5);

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
        var auditTrail = _services.GetService<IAuditTrail>();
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

        // One retry is enough: the unique violation means a concurrent request committed the
        // account, so the second iteration always finds and updates the existing row.
        for (var attempt = 0; ; attempt++)
        {
            await using var context = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            // Fail-closed atomicity (review fix): user/role rows and the audit event share one
            // transaction. The UserProvisioner and AuditTrail both resolve their contexts from the
            // same IDbContextFactory<RadPlanDbContext> (same database), so the audit append is
            // executed on THIS context's open transaction via the transactional AppendAsync
            // overload; the chain advisory lock releases with this transaction's commit/rollback.
            // When no audit trail is registered (contract-only hosts / unit tests), a single
            // SaveChangesAsync is already atomic and no explicit transaction is needed. The
            // transaction is typed as the IDbContextTransaction interface that
            // BeginTransactionAsync actually returns (EF Core relational concrete type is not
            // resolvable from this project).
            await using IDbContextTransaction? transaction = auditTrail is not null
                ? await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
                : null;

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
                try
                {
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateException exception) when (attempt == 0 && IsUniqueViolation(exception))
                {
                    // Another concurrent first request provisioned the same identity first; the
                    // database is the arbiter. Reload and update that account on the next pass —
                    // disposing the transaction rolls this attempt's writes back.
                    continue;
                }

                await AppendAuditEventAsync(
                        auditTrail,
                        context,
                        AuditActions.UserProvisioned,
                        user.UserId.ToString("D"),
                        issuer,
                        subject,
                        roles,
                        cancellationToken).ConfigureAwait(false);

                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }

                return new UserProvisionResult(ToAccount(user), null);
            }

            if (!user.IsActive)
            {
                _logger.LogWarning("Rejected authentication for disabled user {UserId}", user.UserId);
                return new UserProvisionResult(null, "user_disabled");
            }

            var changed = false;
            if (!string.Equals(user.DisplayName, displayName, StringComparison.Ordinal))
            {
                user.DisplayName = displayName;
                changed = true;
            }

            var currentRoles = user.Roles.Select(role => role.Role).OrderBy(role => role, StringComparer.Ordinal).ToList();
            if (!currentRoles.SequenceEqual(roles, StringComparer.Ordinal))
            {
                context.UserRoles.RemoveRange(user.Roles);
                user.Roles = roles.Select(role => new UserRoleRecord { UserId = user.UserId, Role = role }).ToList();
                changed = true;
            }

            if (now - user.LastSeenAt >= LastSeenWriteInterval)
            {
                user.LastSeenAt = now;
                changed = true;
            }

            if (changed)
            {
                user.UpdatedAt = now;
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                await AppendAuditEventAsync(
                    auditTrail,
                    context,
                    AuditActions.UserUpdated,
                    user.UserId.ToString("D"),
                    issuer,
                    subject,
                    roles,
                    cancellationToken).ConfigureAwait(false);

                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            return new UserProvisionResult(ToAccount(user), null);
        }
    }

    // Privileged provisioning actions are audited (T1.5.3). Fail closed: an audit failure aborts
    // the provisioning request so the trail cannot silently fall behind the user store — the
    // append runs inside the caller's transaction, so the user/role writes roll back with it
    // (review fix). Audit is optional at the service-provider level so hosts without persistence
    // (contract-only) and existing unit tests keep working; the server always registers the trail
    // when audit is on.
    private static async Task AppendAuditEventAsync(
        IAuditTrail? auditTrail,
        RadPlanDbContext context,
        string action,
        string userId,
        string issuer,
        string subject,
        IReadOnlyList<string> roles,
        CancellationToken cancellationToken)
    {
        if (auditTrail is null)
        {
            return;
        }

        await auditTrail.AppendAsync(
            new AuditEventDraft
            {
                Action = action,
                ActorIdentity = $"{issuer}|{subject}",
                TargetObjectId = userId,
                Outcome = "ok",
                Payload = new Dictionary<string, object?>
                {
                    ["display_name_changed"] = action == AuditActions.UserUpdated,
                    ["roles"] = roles,
                },
            },
            context,
            cancellationToken).ConfigureAwait(false);
    }

    private static UserAccount ToAccount(UserRecord user) => new(
        user.UserId,
        user.Issuer,
        user.Subject,
        user.DisplayName,
        user.Roles.Select(role => role.Role).OrderBy(role => role, StringComparer.Ordinal).ToList(),
        user.IsActive);

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
