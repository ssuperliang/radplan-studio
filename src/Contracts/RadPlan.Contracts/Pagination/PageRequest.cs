namespace RadPlan.Contracts.Pagination;

/// <summary>
/// Cursor pagination request shared by all collection endpoints: opaque forward-only cursor plus a
/// bounded page size. Cursors are opaque to clients; servers must not accept an expired or
/// tampered cursor as an empty page.
/// </summary>
public sealed record PageRequest
{
    /// <summary>Page size used when the client omits <c>limit</c>.</summary>
    public const int DefaultLimit = 50;

    /// <summary>Largest page size any endpoint accepts.</summary>
    public const int MaxLimit = 200;

    public int Limit { get; init; } = DefaultLimit;

    public string? Cursor { get; init; }

    /// <summary>
    /// Validates query values and applies the default limit. Throws
    /// <see cref="ArgumentOutOfRangeException"/> with an actionable message for out-of-range limits.
    /// </summary>
    public static PageRequest Create(int? limit = null, string? cursor = null)
    {
        var effectiveLimit = limit ?? DefaultLimit;
        if (effectiveLimit < 1 || effectiveLimit > MaxLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(limit),
                effectiveLimit,
                $"Limit must be between 1 and {MaxLimit}; omit it to use the default of {DefaultLimit}.");
        }

        return new PageRequest
        {
            Limit = effectiveLimit,
            Cursor = string.IsNullOrWhiteSpace(cursor) ? null : cursor,
        };
    }
}
