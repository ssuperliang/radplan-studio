using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Security;
using RadPlan.Persistence;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class ClinicalAuthorizationTests
{
    private static UserAccount Account(IEnumerable<string> roles, bool active = true) =>
        new(Guid.NewGuid(), "https://issuer.test", "subject", "Test User", roles.ToArray(), active);

    [Fact]
    public async Task Role_grants_are_global_and_unknown_permissions_or_inactive_users_fail_closed()
    {
        var authorization = new ClinicalAuthorization(new ServiceCollection().BuildServiceProvider());

        var allowed = await authorization.AuthorizeAsync(Account([RadPlanRoleKeys.Admin]), PermissionKeys.SystemSchemaRead);
        Assert.True(allowed.Allowed);
        Assert.Equal(AuthorizationReasons.Role, allowed.Reason);

        var denied = await authorization.AuthorizeAsync(Account([RadPlanRoleKeys.Planner]), PermissionKeys.SystemSchemaRead);
        Assert.False(denied.Allowed);
        Assert.Equal(AuthorizationReasons.PermissionNotGranted, denied.Reason);

        var unknown = await authorization.AuthorizeAsync(Account([RadPlanRoleKeys.Admin]), "made.up.permission");
        Assert.False(unknown.Allowed);
        Assert.Equal(AuthorizationReasons.UnknownPermission, unknown.Reason);

        var inactive = await authorization.AuthorizeAsync(Account([RadPlanRoleKeys.Admin], active: false), PermissionKeys.SystemSchemaRead);
        Assert.False(inactive.Allowed);
        Assert.Equal(AuthorizationReasons.UserInactive, inactive.Reason);
    }

    [Fact]
    public async Task Scoped_fallback_without_persistence_fails_closed()
    {
        var authorization = new ClinicalAuthorization(new ServiceCollection().BuildServiceProvider());
        var user = Account([RadPlanRoleKeys.Planner]);

        var decision = await authorization.AuthorizeAsync(
            user,
            PermissionKeys.DoseCompute,
            new AuthorizationScope(PatientId: "patient-1"));

        Assert.False(decision.Allowed);
        Assert.Equal(AuthorizationReasons.ScopeUnavailable, decision.Reason);
    }

    [Fact]
    public async Task Patient_site_and_course_scope_grants_allow_only_the_matching_scope()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var user = await SeedUserAsync(provider, [RadPlanRoleKeys.Planner], [
            (AuthorizationScopeTypes.Patient, "patient-1", PermissionKeys.DoseCompute),
            (AuthorizationScopeTypes.Site, "site-1", PermissionKeys.SystemSchemaRead),
            (AuthorizationScopeTypes.Course, "course-1", PermissionKeys.DoseCompute),
        ]);
        var authorization = new ClinicalAuthorization(provider);

        var patientGrant = await authorization.AuthorizeAsync(user, PermissionKeys.DoseCompute, new AuthorizationScope(PatientId: "patient-1"));
        Assert.True(patientGrant.Allowed);
        Assert.Equal(AuthorizationReasons.ScopeGrant, patientGrant.Reason);

        var courseGrant = await authorization.AuthorizeAsync(user, PermissionKeys.DoseCompute, new AuthorizationScope(CourseId: "course-1"));
        Assert.True(courseGrant.Allowed);
        Assert.Equal(AuthorizationReasons.ScopeGrant, courseGrant.Reason);

        var siteGrant = await authorization.AuthorizeAsync(user, PermissionKeys.SystemSchemaRead, new AuthorizationScope(SiteId: "site-1"));
        Assert.True(siteGrant.Allowed);
        Assert.Equal(AuthorizationReasons.ScopeGrant, siteGrant.Reason);

        var otherPatient = await authorization.AuthorizeAsync(user, PermissionKeys.DoseCompute, new AuthorizationScope(PatientId: "patient-2"));
        Assert.False(otherPatient.Allowed);
        Assert.Equal(AuthorizationReasons.ScopeMismatch, otherPatient.Reason);

        // Scoped grants never elevate platform-wide (unscoped) checks or other permissions.
        var unscoped = await authorization.AuthorizeAsync(user, PermissionKeys.DoseCompute);
        Assert.False(unscoped.Allowed);
        Assert.Equal(AuthorizationReasons.PermissionNotGranted, unscoped.Reason);

        var globalSchema = await authorization.AuthorizeAsync(user, PermissionKeys.SystemSchemaRead);
        Assert.False(globalSchema.Allowed);
        Assert.Equal(AuthorizationReasons.PermissionNotGranted, globalSchema.Reason);

        var wrongPermission = await authorization.AuthorizeAsync(user, PermissionKeys.PlanApprove, new AuthorizationScope(PatientId: "patient-1"));
        Assert.False(wrongPermission.Allowed);
        Assert.Equal(AuthorizationReasons.PermissionNotGranted, wrongPermission.Reason);

        // A role grant remains allowed without consulting scope grants.
        var roleGrant = await authorization.AuthorizeAsync(user, PermissionKeys.PlanEdit);
        Assert.True(roleGrant.Allowed);
        Assert.Equal(AuthorizationReasons.Role, roleGrant.Reason);
    }

    private static async Task<UserAccount> SeedUserAsync(
        ServiceProvider provider,
        IReadOnlyList<string> roles,
        IReadOnlyList<(string ScopeType, string ScopeId, string Permission)> grants)
    {
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var record = new UserRecord
        {
            UserId = Guid.NewGuid(),
            Issuer = "https://issuer.test",
            Subject = "scoped-user",
            DisplayName = "Scoped User",
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            LastSeenAt = DateTimeOffset.UtcNow,
            Roles = roles.Select(role => new UserRoleRecord { Role = role }).ToList(),
            Scopes = grants.Select(grant => new UserScopeRecord
            {
                ScopeType = grant.ScopeType,
                ScopeId = grant.ScopeId,
                Permission = grant.Permission,
                GrantedAt = DateTimeOffset.UtcNow,
            }).ToList(),
        };
        db.Users.Add(record);
        await db.SaveChangesAsync();
        return new UserAccount(record.UserId, record.Issuer, record.Subject, record.DisplayName, roles, true);
    }

    private static ServiceProvider BuildProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Persistence:ConnectionString"] = connectionString,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        return services.BuildServiceProvider();
    }
}
