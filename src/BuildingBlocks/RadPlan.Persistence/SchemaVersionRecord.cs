namespace RadPlan.Persistence;

/// <summary>Row in <c>platform.schema_versions</c>: the schema version and migration last applied for one schema.</summary>
public sealed class SchemaVersionRecord
{
    public string Schema { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string Migration { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; set; }
}
