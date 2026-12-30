using System.Text.Json.Serialization;

namespace RadPlan.Contracts.Pagination;

/// <summary>
/// Cursor pagination response envelope. <paramref name="NextCursor"/> is <c>null</c> on the last
/// page; clients must treat an absent cursor as the only end-of-collection signal.
/// </summary>
public sealed record PageResponse<T>(IReadOnlyList<T> Items, string? NextCursor)
{
    [JsonIgnore]
    public bool HasMore => NextCursor is not null;
}
