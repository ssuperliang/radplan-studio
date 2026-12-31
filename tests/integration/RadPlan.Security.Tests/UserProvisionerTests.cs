using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RadPlan.Persistence;
using RadPlan.Security.Authentication;
using RadPlan.Security.Identity;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class UserProvisionerTests
{
    [Fact]
    public async Task Provisions_user_once_normalizes_roles_and_updates_identity()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var provisioner = CreateProvisioner(provider);

        var first = await provisioner.EnsureUserAsync(Principal("alice", "Alice Planner", "planner", "PLANNER", "made-up-role"));
        Assert.NotNull(first.Account);
        Assert.Equal(new[] { "planner" }, first.Account!.Roles);
        var userId = first.Account.UserId;

        var second = await provisioner.EnsureUserAsync(Principal("alice", "Alice Physicist", "physicist"));
        Assert.NotNull(second.Account);
        Assert.Equal(userId, second.Account!.UserId);
        Assert.Equal("Alice Physicist", second.Account.DisplayName);
        Assert.Equal(new[] { "physicist" }, second.Account.Roles);

        using var scope = provider.CreateScope();
        var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        var user = await db.Users.Include(item => item.Roles).SingleAsync(item => item.Subject == "alice");
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Equal(new[] { "physicist" }, user.Roles.Select(role => role.Role).ToArray());
    }

    [Fact]
    public async Task Disabled_user_is_rejected_without_being_reactivated()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        using (var scope = provider.CreateScope())
        {
            var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync();
            db.Users.Add(new UserRecord
            {
                UserId = Guid.NewGuid(),
                Issuer = "https://issuer.test",
                Subject = "blocked",
                DisplayName = "Blocked",
                IsActive = false,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                LastSeenAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var provisioner = CreateProvisioner(provider);
        var result = await provisioner.EnsureUserAsync(Principal("blocked", "Blocked", "admin"));

        Assert.Null(result.Account);
        Assert.Equal("user_disabled", result.RejectionReason);
        using var scope2 = provider.CreateScope();
        var factory2 = scope2.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var db2 = await factory2.CreateDbContextAsync();
        Assert.False((await db2.Users.SingleAsync(item => item.Subject == "blocked")).IsActive);
    }

    [Fact]
    public async Task Missing_subject_is_rejected()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        var provisioner = CreateProvisioner(provider);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("iss", "https://issuer.test"),
        ], "test"));

        var result = await provisioner.EnsureUserAsync(principal);

        Assert.Null(result.Account);
        Assert.Equal("missing_identity", result.RejectionReason);
    }

    private static UserProvisioner CreateProvisioner(IServiceProvider provider)
    {
        var options = Options.Create(new RadPlanAuthenticationOptions
        {
            Mode = "Development",
            SigningKey = "0123456789012345678901234567890123456789",
            Audience = "radplan-api",
        });
        return new UserProvisioner(provider, options, TimeProvider.System, NullLogger<UserProvisioner>.Instance);
    }

    private static ClaimsPrincipal Principal(string subject, string name, params string[] roles)
    {
        var claims = new List<Claim>
        {
            new("iss", "https://issuer.test"),
            new("sub", subject),
            new("name", name),
        };
        claims.AddRange(roles.Select(role => new Claim("role", role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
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
