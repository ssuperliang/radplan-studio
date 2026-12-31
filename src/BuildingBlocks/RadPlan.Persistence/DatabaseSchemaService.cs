using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using RadPlan.Contracts.Persistence;

namespace RadPlan.Persistence;

/// <summary>
/// Applies, rolls back and verifies the PostgreSQL schema. All operations are idempotent or fail
/// with an actionable message; schema compatibility is fail-closed (unknown or pending migrations
/// make the database incompatible until the matching server/schema version is deployed).
/// </summary>
public sealed class DatabaseSchemaService
{
    private readonly IServiceProvider _services;
    private readonly PersistenceOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DatabaseSchemaService> _logger;

    public DatabaseSchemaService(
        IServiceProvider services,
        IOptions<PersistenceOptions> options,
        TimeProvider timeProvider,
        ILogger<DatabaseSchemaService> logger)
    {
        _services = services;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public bool IsConfigured => _options.IsConfigured;

    /// <summary>Reports the live schema status without modifying the database.</summary>
    public async Task<SchemaStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.IsConfigured)
        {
            return new SchemaStatus(
                "postgresql",
                Configured: false,
                Reachable: false,
                Compatible: false,
                CurrentVersion: "0.0.0",
                LatestVersion: SchemaCatalog.CurrentVersion,
                CurrentMigration: null,
                LatestMigration: null,
                AppliedMigrations: [],
                PendingMigrations: [],
                UnknownMigrations: [],
                Detail: "Persistence is not configured. Set Persistence:ConnectionString to enable PostgreSQL storage.");
        }

        try
        {
            await using var context = CreateContext();
            if (!await context.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false))
            {
                return Unreachable("PostgreSQL is unreachable. Verify Persistence:ConnectionString and that the database is running.");
            }

            var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var known = context.Database.GetMigrations().ToList();
            var pending = known.Except(applied, StringComparer.Ordinal).ToList();
            var unknown = applied.Except(known, StringComparer.Ordinal).ToList();
            var latestMigration = known.LastOrDefault();
            var currentMigration = applied.LastOrDefault();

            var versions = await ReadSchemaVersionsAsync(context, applied, cancellationToken).ConfigureAwait(false);
            var currentVersion = versions.TryGetValue(ModuleSchemas.Platform, out var version) ? version : "0.0.0";
            var compatible = unknown.Count == 0
                && pending.Count == 0
                && string.Equals(currentVersion, SchemaCatalog.CurrentVersion, StringComparison.Ordinal)
                && CompareVersions(currentVersion, SchemaCatalog.MinimumSupportedVersion) >= 0;

            var detail = compatible
                ? null
                : BuildIncompatibilityDetail(currentVersion, pending, unknown);

            return new SchemaStatus(
                "postgresql",
                Configured: true,
                Reachable: true,
                Compatible: compatible,
                CurrentVersion: currentVersion,
                LatestVersion: SchemaCatalog.CurrentVersion,
                CurrentMigration: currentMigration,
                LatestMigration: latestMigration,
                AppliedMigrations: applied,
                PendingMigrations: pending,
                UnknownMigrations: unknown,
                Detail: detail);
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            _logger.LogError(exception, "PostgreSQL schema status check failed");
            return Unreachable("PostgreSQL schema check failed. Verify Persistence:ConnectionString, database availability and server logs.");
        }
    }

    /// <summary>Applies all pending migrations and records the resulting schema version. Requires a configured database.</summary>
    public async Task<SchemaStatus> ApplyMigrationsAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        await using var context = CreateContext();
        await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        await SyncSchemaVersionsAsync(context, cancellationToken).ConfigureAwait(false);
        return await GetStatusAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Rehearsal/rollback primitive: migrates down to <paramref name="targetMigration"/> (or
    /// <c>"0"</c> to remove every migration). Only a known, already-applied earlier migration or
    /// <c>"0"</c> is accepted, so an arbitrary string cannot silently do nothing.
    /// </summary>
    public async Task<SchemaStatus> RollbackToAsync(string targetMigration, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetMigration);
        EnsureConfigured();

        await using var context = CreateContext();
        var known = context.Database.GetMigrations().ToList();
        var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();

        if (!string.Equals(targetMigration, "0", StringComparison.Ordinal) && !known.Contains(targetMigration, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Unknown rollback target '{targetMigration}'. Use '0' or one of: {string.Join(", ", known)}.",
                nameof(targetMigration));
        }

        if (targetMigration != "0" && !applied.Contains(targetMigration, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Rollback target '{targetMigration}' is not applied to this database; nothing to roll back to.",
                nameof(targetMigration));
        }

        var current = applied.LastOrDefault();
        if (string.Equals(current, targetMigration, StringComparison.Ordinal) || (current is null && targetMigration == "0"))
        {
            throw new InvalidOperationException("Database is already at the requested rollback target.");
        }

        var migrator = context.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(targetMigration, cancellationToken).ConfigureAwait(false);

        if (targetMigration != "0")
        {
            var remaining = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
            if (remaining.Contains(SchemaCatalog.InitialMigrationId, StringComparer.Ordinal))
            {
                await SyncSchemaVersionsAsync(context, cancellationToken).ConfigureAwait(false);
            }
        }

        return await GetStatusAsync(cancellationToken).ConfigureAwait(false);
    }

    private RadPlanDbContext CreateContext()
    {
        var factory = _services.GetRequiredService<IDbContextFactory<RadPlanDbContext>>();
        return factory.CreateDbContext();
    }

    private void EnsureConfigured()
    {
        if (!_options.IsConfigured)
        {
            throw new InvalidOperationException(
                "Persistence is not configured. Set Persistence:ConnectionString before applying or rolling back migrations.");
        }
    }

    private async Task SyncSchemaVersionsAsync(RadPlanDbContext context, CancellationToken cancellationToken)
    {
        var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
        var latestMigration = applied.LastOrDefault()
            ?? throw new InvalidOperationException("No migrations are applied; cannot record a schema version.");
        var now = _timeProvider.GetUtcNow();
        var version = SchemaCatalog.TryGetVersionForMigration(latestMigration, out var mapped)
            ? mapped
            : SchemaCatalog.CurrentVersion;

        var existing = await context.SchemaVersions.ToListAsync(cancellationToken).ConfigureAwait(false);
        context.SchemaVersions.RemoveRange(existing);
        foreach (var schema in ModuleSchemas.All)
        {
            context.SchemaVersions.Add(new SchemaVersionRecord
            {
                Schema = schema,
                Version = version,
                Migration = latestMigration,
                UpdatedAt = now,
            });
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyDictionary<string, string>> ReadSchemaVersionsAsync(
        RadPlanDbContext context,
        IReadOnlyCollection<string> applied,
        CancellationToken cancellationToken)
    {
        if (!applied.Contains(SchemaCatalog.InitialMigrationId, StringComparer.Ordinal))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var rows = await context.SchemaVersions
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.ToDictionary(row => row.Schema, row => row.Version, StringComparer.Ordinal);
    }

    private static string BuildIncompatibilityDetail(
        string currentVersion,
        IReadOnlyCollection<string> pending,
        IReadOnlyCollection<string> unknown)
    {
        if (unknown.Count > 0)
        {
            return $"Database has migrations unknown to this server ({string.Join(", ", unknown)}). Deploy the matching server build or roll back the database.";
        }

        if (pending.Count > 0)
        {
            return $"Database is missing {pending.Count} migration(s) ({string.Join(", ", pending)}). Apply migrations before serving clinical traffic.";
        }

        if (CompareVersions(currentVersion, SchemaCatalog.CurrentVersion) > 0)
        {
            return $"Database schema version {currentVersion} is newer than server version {SchemaCatalog.CurrentVersion}. Deploy the matching server build.";
        }

        if (CompareVersions(currentVersion, SchemaCatalog.MinimumSupportedVersion) < 0)
        {
            return $"Database schema version {currentVersion} is older than the minimum supported version {SchemaCatalog.MinimumSupportedVersion}. Upgrade the schema.";
        }

        return $"Database schema version {currentVersion} does not match the expected version {SchemaCatalog.CurrentVersion}.";
    }

    private static int CompareVersions(string left, string right)
    {
        var leftParsed = Version.TryParse(left, out var l) ? l : new Version(0, 0, 0);
        var rightParsed = Version.TryParse(right, out var r) ? r : new Version(0, 0, 0);
        return leftParsed.CompareTo(rightParsed);
    }

    private static SchemaStatus Unreachable(string detail) =>
        new(
            "postgresql",
            Configured: true,
            Reachable: false,
            Compatible: false,
            CurrentVersion: "0.0.0",
            LatestVersion: SchemaCatalog.CurrentVersion,
            CurrentMigration: null,
            LatestMigration: null,
            AppliedMigrations: [],
            PendingMigrations: [],
            UnknownMigrations: [],
            Detail: detail);
}
