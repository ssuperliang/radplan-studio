namespace RadPlan.Contracts.Errors;

/// <summary>
/// RFC 9457 problem response body used by every RadPlan Studio HTTP endpoint. Mirrored by the
/// <c>Problem</c> schema in <c>radplan-api-v1.json</c> and the generated TypeScript types.
/// <see cref="Code"/> is stable for clients to branch on; <see cref="TraceId"/> links the response
/// to server logs and the audit trail.
/// </summary>
public sealed record ProblemDocument
{
    public string? Type { get; init; }

    public required string Title { get; init; }

    public required int Status { get; init; }

    public string? Detail { get; init; }

    public string? Instance { get; init; }

    public required string Code { get; init; }

    public required string TraceId { get; init; }

    /// <summary>Field-level validation failures keyed by JSON path; present only for validation errors.</summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; init; }
}
