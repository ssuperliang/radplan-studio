using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace RadPlan.Persistence.Tests;

public sealed class DatabaseSchemaServiceTests
{
    [Fact]
    public async Task Unconfigured_persistence_reports_not_configured_with_actionable_detail()
    {
        using var provider = BuildProvider(connectionString: "");
        var service = provider.GetRequiredService<DatabaseSchemaService>();

        var status = await service.GetStatusAsync();

        Assert.False(status.Configured);
        Assert.False(status.Reachable);
        Assert.False(status.Compatible);
        Assert.Contains("Persistence:ConnectionString", status.Detail, StringComparison.Ordinal);
        Assert.Equal(SchemaCatalog.CurrentVersion, status.LatestVersion);
    }

    [Fact]
    public async Task Apply_creates_platform_and_module_schemas_and_records_versions()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        var service = provider.GetRequiredService<DatabaseSchemaService>();

        var status = await service.ApplyMigrationsAsync();

        Assert.True(status.Configured);
        Assert.True(status.Reachable);
        Assert.True(status.Compatible, status.Detail);
        Assert.Equal(SchemaCatalog.CurrentVersion, status.CurrentVersion);
        Assert.Equal(SchemaCatalog.CurrentVersion, status.LatestVersion);
        Assert.Contains(SchemaCatalog.InitialMigrationId, status.AppliedMigrations);
        Assert.Empty(status.PendingMigrations);
        Assert.Empty(status.UnknownMigrations);

        var schemas = await ReadSchemasAsync(database.ConnectionString);
        foreach (var expected in new[] { "platform", "patient", "imaging", "structures", "planning", "dose", "approval", "interoperability", "workspace" })
        {
            Assert.Contains(expected, schemas);
        }

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand("SELECT count(*) FROM platform.schema_versions", connection);
        Assert.Equal(9L, (long)(await count.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Rollback_to_zero_removes_all_schemas_and_reapply_succeeds()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        var service = provider.GetRequiredService<DatabaseSchemaService>();

        await service.ApplyMigrationsAsync();
        var rolledBack = await service.RollbackToAsync("0");

        Assert.True(rolledBack.Reachable);
        Assert.False(rolledBack.Compatible);
        Assert.Empty(rolledBack.AppliedMigrations);
        Assert.Equal("0.0.0", rolledBack.CurrentVersion);
        Assert.NotEmpty(rolledBack.PendingMigrations);
        Assert.Contains("Apply migrations", rolledBack.Detail, StringComparison.Ordinal);
        var schemasAfterRollback = await ReadSchemasAsync(database.ConnectionString);
        Assert.DoesNotContain("platform", schemasAfterRollback);
        Assert.DoesNotContain("patient", schemasAfterRollback);

        var reapplied = await service.ApplyMigrationsAsync();
        Assert.True(reapplied.Compatible, reapplied.Detail);
        Assert.Contains("platform", await ReadSchemasAsync(database.ConnectionString));
    }

    [Fact]
    public async Task Rollback_to_initial_migration_restores_previous_version_and_removes_artifact_table()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        var service = provider.GetRequiredService<DatabaseSchemaService>();
        await service.ApplyMigrationsAsync();

        var rolledBack = await service.RollbackToAsync(SchemaCatalog.InitialMigrationId);

        Assert.True(rolledBack.Reachable);
        Assert.False(rolledBack.Compatible);
        Assert.Equal(SchemaCatalog.InitialVersion, rolledBack.CurrentVersion);
        Assert.Contains("20261231021240_AddArtifactMetadata", rolledBack.PendingMigrations);
        Assert.DoesNotContain("AddArtifactMetadata", rolledBack.AppliedMigrations);
        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var exists = new NpgsqlCommand(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'platform' AND table_name = 'artifacts'",
                connection);
            Assert.Equal(0L, (long)(await exists.ExecuteScalarAsync())!);
        }

        var reapplied = await service.ApplyMigrationsAsync();
        Assert.True(reapplied.Compatible, reapplied.Detail);
        Assert.Equal(SchemaCatalog.CurrentVersion, reapplied.CurrentVersion);
    }

    [Fact]
    public async Task Apply_creates_user_scope_grants_table_and_rollback_to_initial_removes_it()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        var service = provider.GetRequiredService<DatabaseSchemaService>();
        await service.ApplyMigrationsAsync();

        Assert.True(await TableExistsAsync(database.ConnectionString, "user_scopes"));
        Assert.True(await TableExistsAsync(database.ConnectionString, "user_roles"));

        var rolledBack = await service.RollbackToAsync(SchemaCatalog.InitialMigrationId);

        Assert.True(rolledBack.Reachable);
        Assert.Equal(SchemaCatalog.InitialVersion, rolledBack.CurrentVersion);
        Assert.Contains("20261231023144_AddUserScopes", rolledBack.PendingMigrations);
        Assert.False(await TableExistsAsync(database.ConnectionString, "user_scopes"));
        Assert.False(await TableExistsAsync(database.ConnectionString, "user_roles"));
    }

    private static async Task<bool> TableExistsAsync(string connectionString, string tableName)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'platform' AND table_name = @name",
            connection);
        command.Parameters.AddWithValue("name", tableName);
        return (long)(await command.ExecuteScalarAsync())! > 0;
    }

    [Fact]
    public async Task Unknown_applied_migration_marks_database_incompatible()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        var service = provider.GetRequiredService<DatabaseSchemaService>();
        await service.ApplyMigrationsAsync();

        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var locate = new NpgsqlCommand(
                "SELECT table_schema FROM information_schema.tables WHERE table_name = '__EFMigrationsHistory'",
                connection);
            var historySchema = (string)(await locate.ExecuteScalarAsync())!;
            await using var insert = new NpgsqlCommand(
                $"INSERT INTO \"{historySchema}\".\"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('999912310000_FutureMigration', '10.0.1')",
                connection);
            await insert.ExecuteNonQueryAsync();
        }

        var status = await service.GetStatusAsync();

        Assert.True(status.Reachable);
        Assert.False(status.Compatible);
        Assert.Contains("999912310000_FutureMigration", status.UnknownMigrations);
        Assert.Contains("unknown to this server", status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rollback_rejects_unknown_target_and_already_at_target()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        if (!database.IsAvailable) return;

        using var provider = BuildProvider(database.ConnectionString);
        var service = provider.GetRequiredService<DatabaseSchemaService>();

        await Assert.ThrowsAsync<ArgumentException>(() => service.RollbackToAsync("not-a-migration"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RollbackToAsync("0"));

        var applied = await service.ApplyMigrationsAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RollbackToAsync(applied.CurrentMigration!));
    }

    [Fact]
    public async Task Invalid_connection_string_fails_configuration_validation()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Persistence:ConnectionString"] = "this is not a connection string",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPersistence(configuration);
        using var provider = services.BuildServiceProvider();
        var validator = provider.GetRequiredService<Microsoft.Extensions.Options.IStartupValidator>();

        var exception = Record.Exception(() => validator.Validate());

        Assert.NotNull(exception);
        Assert.Contains("Persistence:ConnectionString", exception!.Message, StringComparison.Ordinal);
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

    private static async Task<HashSet<string>> ReadSchemasAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT schema_name FROM information_schema.schemata", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var schemas = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync())
        {
            schemas.Add(reader.GetString(0));
        }

        return schemas;
    }
}
