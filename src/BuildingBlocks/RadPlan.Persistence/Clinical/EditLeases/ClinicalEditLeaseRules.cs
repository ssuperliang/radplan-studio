namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Pure rules for renewable edit leases (F2.1 T2.1.5). Specification-based oracle: exercised by
/// always-running unit tests and applied by <see cref="ClinicalEditLeaseService"/> so the service
/// paths cannot drift. Leases expire lazily — every consumer compares the stored absolute expiry
/// with the current instant; there is no background sweeper.
/// </summary>
public static class ClinicalEditLeaseRules
{
    /// <summary>Lower bound for any lease TTL (acquired or renewed), in seconds.</summary>
    public const int MinTtlSeconds = 30;

    /// <summary>Upper bound for any lease TTL (acquired or renewed), in seconds.</summary>
    public const int MaxTtlSeconds = 3600;

    /// <summary>True when the lease expired at or before <paramref name="now"/> (lazy expiry check).</summary>
    public static bool IsExpired(DateTimeOffset expiresAt, DateTimeOffset now) => expiresAt <= now;

    /// <summary>
    /// Resolves the effective TTL: a non-positive request falls back to the configured default;
    /// explicit requests are clamped into [<see cref="MinTtlSeconds"/>, <see cref="MaxTtlSeconds"/>]
    /// so a caller can neither hold a lease indefinitely nor create a degenerate zero-length one.
    /// </summary>
    public static int ResolveTtlSeconds(int requestedTtlSeconds, int configuredDefaultTtlSeconds)
    {
        var effective = requestedTtlSeconds > 0 ? requestedTtlSeconds : configuredDefaultTtlSeconds;
        return Math.Clamp(effective, MinTtlSeconds, MaxTtlSeconds);
    }

    /// <summary>Validates the configured default TTL with an actionable message.</summary>
    public static string DescribeInvalidDefaultTtl(int configuredDefaultTtlSeconds) =>
        $"Persistence:ClinicalEditLeaseDefaultTtlSeconds must be between {MinTtlSeconds} and {MaxTtlSeconds} (got {configuredDefaultTtlSeconds}).";

    /// <summary>Actionable diagnostic for a lease held by another actor.</summary>
    public static ClinicalDiagnostic DescribeHeldByOther(string holderIdentity, DateTimeOffset expiresAt) =>
        new("clinical_edit_lease.held_by_other",
            $"The object is locked by an active edit lease held by '{holderIdentity}' until {expiresAt:O}. Wait for expiry, release coordination is required, or retry after the lease lapses.");

    /// <summary>Actionable diagnostic for a renewal refused because the lease already expired.</summary>
    public static ClinicalDiagnostic DescribeExpired(Guid leaseId) =>
        new("clinical_edit_lease.expired",
            $"Lease {leaseId} expired before renewal; acquire a new lease to continue editing.");

    /// <summary>Actionable diagnostic for a lease operation by a non-holder.</summary>
    public static ClinicalDiagnostic DescribeNotHolder(Guid leaseId, string actorIdentity) =>
        new("clinical_edit_lease.not_holder",
            $"Lease {leaseId} is held by another actor; only the current holder may renew or release it (request came from '{actorIdentity}').");

    /// <summary>Actionable diagnostic for a renewal that lost a concurrent race (review fix F8).</summary>
    public static ClinicalDiagnostic DescribeRenewalConflict(Guid leaseId) =>
        new("clinical_edit_lease.renewal_conflict",
            $"Lease {leaseId} changed concurrently (for example its expiry was taken over by another actor); re-read the lease state and retry.");
}
