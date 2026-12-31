using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Renewable edit-lease service (F2.1 T2.1.5). At most one active lease exists per clinical
/// object (enforced by a unique index). Acquisition, renewal and write-side checks evaluate
/// expiry lazily against the stored absolute expiry — no background sweeper. The service is a
/// singleton over the context factory and enforces an explicit <see cref="ClinicalActor"/> on
/// every call; enforcement against the HTTP surface lands in the API layer.
/// </summary>
public sealed class ClinicalEditLeaseService
{
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly PersistenceOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ClinicalEditLeaseService> _logger;

    public ClinicalEditLeaseService(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        IOptions<PersistenceOptions> options,
        TimeProvider timeProvider,
        ILogger<ClinicalEditLeaseService> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (_options.ClinicalEditLeaseDefaultTtlSeconds is < ClinicalEditLeaseRules.MinTtlSeconds or > ClinicalEditLeaseRules.MaxTtlSeconds)
        {
            throw new InvalidOperationException(ClinicalEditLeaseRules.DescribeInvalidDefaultTtl(_options.ClinicalEditLeaseDefaultTtlSeconds));
        }
    }

    /// <summary>
    /// Acquires (or re-acquires/takes over) the edit lease of an object. An unexpired lease held
    /// by another actor is refused with <see cref="LeaseAcquisitionOutcome.HeldByOther"/>; an
    /// expired lease is taken over with a fresh lease id so stale holder handles are invalidated.
    /// Concurrent acquisition races are resolved by the unique object index (fail closed).
    /// </summary>
    public async Task<LeaseAcquisitionResult> AcquireAsync(
        ClinicalActor actor,
        Guid objectId,
        int? ttlSeconds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var ttl = ClinicalEditLeaseRules.ResolveTtlSeconds(ttlSeconds ?? 0, _options.ClinicalEditLeaseDefaultTtlSeconds);
        var now = _timeProvider.GetUtcNow();
        var expiresAt = now.AddSeconds(ttl);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        _ = await context.ClinicalObjects.FindAsync(new object[] { objectId }, cancellationToken).ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException($"Clinical object {objectId} does not exist; edit leases require a registered object.");

        var existing = await context.ClinicalEditLeases
            .SingleOrDefaultAsync(row => row.ObjectId == objectId, cancellationToken)
            .ConfigureAwait(false);

        ClinicalEditLeaseRecord lease;
        LeaseAcquisitionOutcome outcome;
        if (existing is null)
        {
            lease = NewLease(objectId, actor.Identity, now, expiresAt);
            outcome = LeaseAcquisitionOutcome.Acquired;
            context.ClinicalEditLeases.Add(lease);
        }
        else if (ClinicalEditLeaseRules.IsExpired(existing.ExpiresAt, now))
        {
            // Lazy expiry: the row is taken over with a fresh id so a stale handle held by the
            // previous holder cannot renew or release this lease afterwards.
            lease = NewLease(objectId, actor.Identity, now, expiresAt);
            lease.RenewCount = 0;
            context.ClinicalEditLeases.Remove(existing);
            context.ClinicalEditLeases.Add(lease);
            outcome = LeaseAcquisitionOutcome.TakenOverExpired;
        }
        else if (existing.HolderIdentity == actor.Identity)
        {
            existing.ExpiresAt = expiresAt;
            existing.UpdatedAt = now;
            lease = existing;
            outcome = LeaseAcquisitionOutcome.ReacquiredByHolder;
        }
        else
        {
            return new LeaseAcquisitionResult(
                LeaseAcquisitionOutcome.HeldByOther,
                existing.LeaseId,
                existing.HolderIdentity,
                existing.ExpiresAt,
                [ClinicalEditLeaseRules.DescribeHeldByOther(existing.HolderIdentity, existing.ExpiresAt)]);
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent takeover replaced the row between the read and the write (review fix
            // F8): re-read and report the winner's state instead of retrying.
            var winner = await context.ClinicalEditLeases
                .AsNoTracking()
                .SingleOrDefaultAsync(row => row.ObjectId == objectId, cancellationToken)
                .ConfigureAwait(false);
            return new LeaseAcquisitionResult(
                LeaseAcquisitionOutcome.HeldByOther,
                winner?.LeaseId,
                winner?.HolderIdentity,
                winner?.ExpiresAt,
                [ClinicalEditLeaseRules.DescribeHeldByOther(winner?.HolderIdentity ?? "unknown", winner?.ExpiresAt ?? expiresAt)]);
        }
        catch (DbUpdateException exception) when (IsUniqueLeaseViolation(exception))
        {
            // Two acquirers raced past the empty check; the unique index admitted exactly one.
            // Re-read and report the winner's state instead of retrying (fail closed, no spin).
            var winner = await context.ClinicalEditLeases
                .AsNoTracking()
                .SingleOrDefaultAsync(row => row.ObjectId == objectId, cancellationToken)
                .ConfigureAwait(false);
            return new LeaseAcquisitionResult(
                LeaseAcquisitionOutcome.HeldByOther,
                winner?.LeaseId,
                winner?.HolderIdentity,
                winner?.ExpiresAt,
                [ClinicalEditLeaseRules.DescribeHeldByOther(winner?.HolderIdentity ?? "unknown", winner?.ExpiresAt ?? expiresAt)]);
        }

        _logger.LogInformation(
            "Edit lease {LeaseId} for object {ObjectId} {Outcome} by {Actor} (expires {ExpiresAt:O})",
            lease.LeaseId, objectId, outcome, actor.Identity, lease.ExpiresAt);
        return new LeaseAcquisitionResult(outcome, lease.LeaseId, lease.HolderIdentity, lease.ExpiresAt, []);
    }

    /// <summary>Extends the caller's lease. Renewal after expiry is refused — acquire again instead.</summary>
    public async Task<LeaseRenewalResult> RenewAsync(
        ClinicalActor actor,
        Guid leaseId,
        int? ttlSeconds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var ttl = ClinicalEditLeaseRules.ResolveTtlSeconds(ttlSeconds ?? 0, _options.ClinicalEditLeaseDefaultTtlSeconds);
        var now = _timeProvider.GetUtcNow();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var lease = await context.ClinicalEditLeases
            .SingleOrDefaultAsync(row => row.LeaseId == leaseId, cancellationToken)
            .ConfigureAwait(false);
        if (lease is null)
        {
            return new LeaseRenewalResult(LeaseRenewalOutcome.NotFound, null, Guid.Empty, null, []);
        }

        if (ClinicalEditLeaseRules.IsExpired(lease.ExpiresAt, now))
        {
            return new LeaseRenewalResult(LeaseRenewalOutcome.Expired, lease.LeaseId, lease.ObjectId, lease.ExpiresAt, [ClinicalEditLeaseRules.DescribeExpired(leaseId)]);
        }

        if (lease.HolderIdentity != actor.Identity)
        {
            return new LeaseRenewalResult(LeaseRenewalOutcome.NotHolder, lease.LeaseId, lease.ObjectId, lease.ExpiresAt, [ClinicalEditLeaseRules.DescribeNotHolder(leaseId, actor.Identity)]);
        }

        lease.ExpiresAt = now.AddSeconds(ttl);
        lease.RenewCount++;
        lease.UpdatedAt = now;
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Read-modify-write lost a concurrent race (review fix F8): an expired takeover or
            // another holder transition happened between the read and the write. Fail closed with
            // an actionable conflict instead of overwriting the winner.
            return new LeaseRenewalResult(
                LeaseRenewalOutcome.ConcurrencyConflict,
                lease.LeaseId,
                lease.ObjectId,
                lease.ExpiresAt,
                [ClinicalEditLeaseRules.DescribeRenewalConflict(leaseId)]);
        }

        _logger.LogInformation(
            "Edit lease {LeaseId} renewed by {Actor} (renewal #{RenewCount}, expires {ExpiresAt:O})",
            leaseId, actor.Identity, lease.RenewCount, lease.ExpiresAt);
        return new LeaseRenewalResult(LeaseRenewalOutcome.Renewed, lease.LeaseId, lease.ObjectId, lease.ExpiresAt, []);
    }

    /// <summary>Releases the caller's lease (delete). Releasing after expiry is still allowed for the holder (cleanup).</summary>
    public async Task<LeaseReleaseResult> ReleaseAsync(
        ClinicalActor actor,
        Guid leaseId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var lease = await context.ClinicalEditLeases
            .SingleOrDefaultAsync(row => row.LeaseId == leaseId, cancellationToken)
            .ConfigureAwait(false);
        if (lease is null)
        {
            return new LeaseReleaseResult(LeaseReleaseOutcome.NotFound, []);
        }

        if (lease.HolderIdentity != actor.Identity)
        {
            return new LeaseReleaseResult(LeaseReleaseOutcome.NotHolder, [ClinicalEditLeaseRules.DescribeNotHolder(leaseId, actor.Identity)]);
        }

        context.ClinicalEditLeases.Remove(lease);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Edit lease {LeaseId} released by {Actor}", leaseId, actor.Identity);
        return new LeaseReleaseResult(LeaseReleaseOutcome.Released, []);
    }

    /// <summary>Returns the current lease state of an object (expired leases are reported as-is with <paramref name="snapshot.IsExpired"/>), or null when none exists.</summary>
    public async Task<EditLeaseSnapshot?> GetStateAsync(Guid objectId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var lease = await context.ClinicalEditLeases
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.ObjectId == objectId, cancellationToken)
            .ConfigureAwait(false);
        if (lease is null)
        {
            return null;
        }

        return new EditLeaseSnapshot(
            lease.LeaseId,
            lease.ObjectId,
            lease.HolderIdentity,
            lease.AcquiredAt,
            lease.ExpiresAt,
            lease.RenewCount,
            ClinicalEditLeaseRules.IsExpired(lease.ExpiresAt, _timeProvider.GetUtcNow()));
    }

    /// <summary>
    /// Write-side mutual-exclusion check: refuses when an unexpired lease exists that the given
    /// actor does not hold. No lease (or the actor's own lease, or an expired one) allows the
    /// write; the revision token (If-Match) remains the authoritative overwrite guard.
    /// </summary>
    public async Task<LeaseWriteCheckResult> EnsureWritableByAsync(
        ClinicalActor actor,
        Guid objectId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var state = await GetStateAsync(objectId, cancellationToken).ConfigureAwait(false);
        if (state is not null && !state.IsExpired && state.HolderIdentity != actor.Identity)
        {
            return new LeaseWriteCheckResult(
                false,
                state.LeaseId,
                state.HolderIdentity,
                state.ExpiresAt,
                [ClinicalEditLeaseRules.DescribeHeldByOther(state.HolderIdentity!, state.ExpiresAt!.Value)]);
        }

        return new LeaseWriteCheckResult(true, null, null, null, []);
    }

    private static ClinicalEditLeaseRecord NewLease(Guid objectId, string holder, DateTimeOffset now, DateTimeOffset expiresAt) => new()
    {
        LeaseId = Guid.NewGuid(),
        ObjectId = objectId,
        HolderIdentity = holder,
        AcquiredAt = now,
        ExpiresAt = expiresAt,
        RenewCount = 0,
        CreatedAt = now,
        UpdatedAt = now,
    };

    private static bool IsUniqueLeaseViolation(DbUpdateException exception) =>
        exception.InnerException?.Message.Contains("object_edit_leases_object_id", StringComparison.OrdinalIgnoreCase) == true
        || exception.Message.Contains("object_edit_leases_object_id", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Result of the write-side lease check used before clinical content mutations.</summary>
public sealed record LeaseWriteCheckResult(
    bool Writable,
    Guid? BlockingLeaseId,
    string? BlockingHolderIdentity,
    DateTimeOffset? BlockingExpiresAt,
    IReadOnlyList<ClinicalDiagnostic> Diagnostics);
