namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Renewable edit lease over one canonical clinical object (F2.1 T2.1.5). An active lease is an
/// advisory, server-enforced advisory lock on the *edit session* of an object: at most one lease
/// exists per object (unique index), it is held by exactly one actor identity and expires
/// lazily — expiry is evaluated against <see cref="ClinicalEditLeaseRecord.ExpiresAt"/> at
/// acquire/renew/write time, never by a background sweeper. Leases complement the revision token
/// (ETag/If-Match): the token prevents silent overwrites of a specific revision, the lease keeps
/// concurrent editors from interleaving edit sessions in the first place.
/// </summary>
public sealed class ClinicalEditLeaseRecord
{
    public Guid LeaseId { get; set; }

    public Guid ObjectId { get; set; }

    /// <summary>Opaque identity of the leasing actor (<c>issuer|subject</c>); never empty.</summary>
    public string HolderIdentity { get; set; } = string.Empty;

    public DateTimeOffset AcquiredAt { get; set; }

    /// <summary>Absolute expiry instant; leases are expired lazily by comparing with current time.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Number of successful renewals since acquisition (observability only).</summary>
    public int RenewCount { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Outcome of an edit-lease acquisition attempt.</summary>
public enum LeaseAcquisitionOutcome
{
    /// <summary>The object had no lease; a new lease was created for the caller.</summary>
    Acquired,

    /// <summary>The previous lease had expired and was taken over (fresh lease id, new holder).</summary>
    TakenOverExpired,

    /// <summary>The caller already held the lease; the expiry was extended (acquisition acts as renewal).</summary>
    ReacquiredByHolder,

    /// <summary>An unexpired lease held by another actor exists; nothing was changed.</summary>
    HeldByOther,
}

/// <summary>Outcome of an edit-lease renewal attempt.</summary>
public enum LeaseRenewalOutcome
{
    Renewed,

    /// <summary>The lease expired before renewal; the caller must acquire a new lease.</summary>
    Expired,

    /// <summary>The lease is held by another actor.</summary>
    NotHolder,

    /// <summary>
    /// The renewal lost a concurrent race (e.g. an expired takeover replaced the row); the caller
    /// must re-read the lease state and retry (review fix F8).
    /// </summary>
    ConcurrencyConflict,

    /// <summary>No lease with the given id exists.</summary>
    NotFound,
}

/// <summary>Outcome of an edit-lease release attempt.</summary>
public enum LeaseReleaseOutcome
{
    Released,

    /// <summary>No lease with the given id exists.</summary>
    NotFound,

    /// <summary>The lease is held by another actor.</summary>
    NotHolder,
}

/// <summary>Result of an edit-lease acquisition attempt.</summary>
public sealed record LeaseAcquisitionResult(
    LeaseAcquisitionOutcome Outcome,
    Guid? LeaseId,
    string? HolderIdentity,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

/// <summary>Result of an edit-lease renewal attempt.</summary>
public sealed record LeaseRenewalResult(
    LeaseRenewalOutcome Outcome,
    Guid? LeaseId,
    Guid ObjectId,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

/// <summary>Result of an edit-lease release attempt.</summary>
public sealed record LeaseReleaseResult(
    LeaseReleaseOutcome Outcome,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);

/// <summary>Current lease state of one object; null <see cref="LeaseId"/> means no lease exists.</summary>
public sealed record EditLeaseSnapshot(
    Guid? LeaseId,
    Guid ObjectId,
    string? HolderIdentity,
    DateTimeOffset? AcquiredAt,
    DateTimeOffset? ExpiresAt,
    int RenewCount,
    bool IsExpired);
