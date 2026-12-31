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

    [Fact]
    public async Task Writes_only_changed_identity_and_throttles_last_seen_updates()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();

        var start = new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(start);
        var provisioner = CreateProvisioner(provider, clock);

        var first = await provisioner.EnsureUserAsync(Principal("throttle", "Throttle User", "planner"));
        Assert.NotNull(first.Account);

        // Within the write interval an identical login must not touch the row.
        clock.Now = start.AddMinutes(1);
        var unchanged = await provisioner.EnsureUserAsync(Principal("throttle", "Throttle User", "planner"));
        Assert.NotNull(unchanged.Account);
        var afterUnchanged = await ReadUserAsync(provider, "throttle");
        Assert.Equal(start, afterUnchanged.LastSeenAt);
        Assert.Equal(start, afterUnchanged.UpdatedAt);

        // Once the interval has elapsed, last_seen_at advances.
        clock.Now = start.AddMinutes(6);
        await provisioner.EnsureUserAsync(Principal("throttle", "Throttle User", "planner"));
        var afterInterval = await ReadUserAsync(provider, "throttle");
        Assert.Equal(clock.Now, afterInterval.LastSeenAt);
        Assert.Equal(clock.Now, afterInterval.UpdatedAt);

        // A real change (display name) is persisted immediately without advancing last_seen_at.
        var renamedAt = clock.Now.AddSeconds(30);
        clock.Now = renamedAt;
        await provisioner.EnsureUserAsync(Principal("throttle", "Renamed User", "planner"));
        var afterRename = await ReadUserAsync(provider, "throttle");
        Assert.Equal("Renamed User", afterRename.DisplayName);
        Assert.Equal(renamedAt, afterRename.UpdatedAt);
        Assert.Equal(start.AddMinutes(6), afterRename.LastSeenAt);
    }

    [Fact]
    public async Task Concurrent_first_requests_provision_exactly_one_account()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        await provider.GetRequiredService<DatabaseSchemaService>().ApplyMigrationsAsync();
        var provisioner = CreateProvisioner(provider);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            provisioner.EnsureUserAsync(Principal("race", "Race User", "planner"))));

        Assert.All(results, result => Assert.NotNull(result.Account));
        Assert.Single(results.Select(result => result.Account!.UserId).Distinct());

        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        var user = await db.Users.Include(item => item.Roles).SingleAsync(item => item.Subject == "race");
        Assert.Equal("Race User", user.DisplayName);
        Assert.Equal(new[] { "planner" }, user.Roles.Select(role => role.Role).ToArray());
    }

    private static async Task<UserRecord> ReadUserAsync(IServiceProvider provider, string subject)
    {
        using var scope = provider.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        return await db.Users.AsNoTracking().SingleAsync(item => item.Subject == subject);
    }

    private static UserProvisioner CreateProvisioner(IServiceProvider provider, TimeProvider? timeProvider = null)
    {
        var options = Options.Create(new RadPlanAuthenticationOptions
        {
            Mode = "Development",
            SigningKey = "0123456789012345678901234567890123456789",
            Audience = "radplan-api",
        });
        return new UserProvisioner(provider, options, timeProvider ?? TimeProvider.System, NullLogger<UserProvisioner>.Instance);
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
