using Microsoft.Extensions.Options;
using Npgsql;

namespace RadPlan.Persistence;

/// <summary>Validates the persistence configuration at startup with actionable messages.</summary>
public sealed class PersistenceOptionsValidator : IValidateOptions<PersistenceOptions>
{
    public ValidateOptionsResult Validate(string? name, PersistenceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (options.CommandTimeoutSeconds is < 1 or > 300)
        {
            failures.Add("Persistence:CommandTimeoutSeconds must be between 1 and 300.");
        }

        if (options.ClinicalEditLeaseDefaultTtlSeconds is < Clinical.ClinicalEditLeaseRules.MinTtlSeconds or > Clinical.ClinicalEditLeaseRules.MaxTtlSeconds)
        {
            failures.Add(Clinical.ClinicalEditLeaseRules.DescribeInvalidDefaultTtl(options.ClinicalEditLeaseDefaultTtlSeconds));
        }

        if (options.IsConfigured)
        {
            try
            {
                var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString);
                if (string.IsNullOrWhiteSpace(builder.Host))
                {
                    failures.Add("Persistence:ConnectionString must specify Host.");
                }

                if (string.IsNullOrWhiteSpace(builder.Database))
                {
                    failures.Add("Persistence:ConnectionString must specify Database.");
                }

                if (options.ApplyMigrationsOnStartup && builder.Pooling)
                {
                    failures.Add("Persistence:ApplyMigrationsOnStartup requires Persistence:ConnectionString with Pooling=false.");
                }
            }
            catch (ArgumentException)
            {
                failures.Add("Persistence:ConnectionString is not a valid PostgreSQL connection string.");
            }
        }

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
