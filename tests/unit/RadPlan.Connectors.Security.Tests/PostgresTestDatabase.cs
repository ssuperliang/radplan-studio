using Npgsql;

namespace RadPlan.Connectors.Security.Tests;

/// <summary>
/// Creates an isolated database on the PostgreSQL server named by <c>RADPLAN_TEST_POSTGRES</c>.
/// When the variable is absent the test is skipped with a documented reason so a plain
/// <c>dotnet test</c> works without external services; CI sets it with a PostgreSQL service.
/// </summary>
internal sealed class PostgresTestDatabase : IAsyncDisposable
{
    public const string SkipReason =
        "Set RADPLAN_TEST_POSTGRES to a PostgreSQL connection string (for example Host=localhost;Port=5432;Database=postgres;Username=radplan;Password=radplan) to run PostgreSQL integration tests.";

    private readonly string _adminConnectionString;
    private readonly string _databaseName;

    private PostgresTestDatabase(bool isAvailable, string adminConnectionString, string databaseName, string connectionString)
    {
        IsAvailable = isAvailable;
        _adminConnectionString = adminConnectionString;
        _databaseName = databaseName;
        ConnectionString = connectionString;
    }

    public bool IsAvailable { get; }

    public string ConnectionString { get; }

    public static async Task<PostgresTestDatabase> CreateAsync()
    {
        var configured = Environment.GetEnvironmentVariable("RADPLAN_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(configured))
        {
            return new PostgresTestDatabase(false, string.Empty, string.Empty, string.Empty);
        }

        var adminBuilder = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = "postgres",
            Pooling = false,
        };
        var databaseName = "radplan_test_" + Guid.NewGuid().ToString("N")[..12];

        await using (var admin = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        var testBuilder = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = databaseName,
            Pooling = false,
        };
        return new PostgresTestDatabase(true, adminBuilder.ConnectionString, databaseName, testBuilder.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        if (!IsAvailable)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }
}
