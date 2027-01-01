namespace RadPlan.Persistence.Clinical;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RadPlan.Contracts;
using RadPlan.Contracts.Errors;

/// <summary>
/// Records, lists and enforces machine-readable interface capability profiles (T2.3.3,
/// TPS-FR-144). Refresh overwrites the row for a (source kind, label) pair atomically; pinned
/// profiles refuse silent overwrites. <see cref="EnsureOperationAllowedAsync"/> is the pre-flight
/// gate callers run BEFORE any transfer.
/// </summary>
public sealed class ConnectorCapabilityProfileService
{
    private readonly IDbContextFactory<RadPlanDbContext> _contextFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ConnectorCapabilityProfileService> _logger;

    public ConnectorCapabilityProfileService(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        TimeProvider timeProvider,
        ILogger<ConnectorCapabilityProfileService> logger)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Refresh request (all values come from the connector's declared capabilities).</summary>
    public sealed record ProfileRefreshRequest(
        string SourceKind,
        string SourceLabel,
        string SdkVersion,
        string AdapterName,
        string AdapterVersion,
        bool SupportsQuery,
        bool SupportsRetrieve,
        bool SupportsStore,
        bool SupportsPush,
        IReadOnlyList<string> SupportedSopClasses,
        IReadOnlyList<string> SupportedTransferSyntaxes,
        IReadOnlyList<string> Protocols,
        bool Pinned = false,
        bool AcknowledgePinnedChange = false);

    /// <summary>PHI-free profile view (logs/API payloads).</summary>
    public sealed record ProfileView(
        Guid ProfileId,
        string SourceKind,
        string SourceLabel,
        string SdkVersion,
        string AdapterName,
        string AdapterVersion,
        bool SupportsQuery,
        bool SupportsRetrieve,
        bool SupportsStore,
        bool SupportsPush,
        IReadOnlyList<string> SupportedSopClasses,
        IReadOnlyList<string> SupportedTransferSyntaxes,
        IReadOnlyList<string> Protocols,
        bool Pinned,
        DateTimeOffset RecordedAt,
        DateTimeOffset UpdatedAt);

    /// <summary>Records or refreshes the profile for one configured source endpoint.</summary>
    public async Task<ProfileView> RecordAsync(ClinicalActor actor, ProfileRefreshRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SourceKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SourceLabel);

        var now = _timeProvider.GetUtcNow();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var sourceKind = request.SourceKind.Trim();
        var sourceLabel = request.SourceLabel.Trim();

        // The advisory lock only exists for the duration of a transaction: without an explicit
        // transaction the xact lock is released as soon as the SELECT autocommits, so two
        // concurrent refreshes could still interleave. hashtext() is deterministic across server
        // processes (unlike string.GetHashCode) so every instance contends on the same key.
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtext({0}))",
            new object[] { $"capability-profile\u001f{sourceKind}\u001f{sourceLabel}" },
            cancellationToken).ConfigureAwait(false);

        var existing = await context.ConnectorCapabilityProfiles
            .SingleOrDefaultAsync(row => row.SourceKind == sourceKind && row.SourceLabel == sourceLabel, cancellationToken)
            .ConfigureAwait(false);

        // Pinned profiles are verified evidence: a refresh (or an unpin) only happens when the
        // caller explicitly acknowledges that it is changing pinned evidence.
        if (existing is not null && existing.Pinned && !request.AcknowledgePinnedChange)
        {
            throw new ClinicalConflictException(
                RadPlanErrorCodes.CapabilityProfilePinned,
                $"Capability profile for {sourceLabel} ({sourceKind}) is pinned evidence; re-submit the refresh with explicit acknowledgement (acknowledgePinnedRefresh=true) to refresh or unpin it.");
        }

        if (existing is null)
        {
            existing = new ConnectorCapabilityProfileRecord
            {
                ProfileId = Guid.NewGuid(),
                SourceKind = sourceKind,
                SourceLabel = sourceLabel,
                RecordedByIdentity = actor.Identity,
                RecordedAt = now,
            };
            context.ConnectorCapabilityProfiles.Add(existing);
        }

        existing.SdkVersion = request.SdkVersion.Trim();
        existing.AdapterName = request.AdapterName.Trim();
        existing.AdapterVersion = request.AdapterVersion.Trim();
        existing.SupportsQuery = request.SupportsQuery;
        existing.SupportsRetrieve = request.SupportsRetrieve;
        existing.SupportsStore = request.SupportsStore;
        existing.SupportsPush = request.SupportsPush;
        existing.SupportedSopClasses = request.SupportedSopClasses.ToList();
        existing.SupportedTransferSyntaxes = request.SupportedTransferSyntaxes.ToList();
        existing.Protocols = request.Protocols.ToList();
        existing.Pinned = request.Pinned;
        existing.UpdatedAt = now;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Recorded capability profile {ProfileId} for source {SourceLabel} ({SourceKind}) by {Actor}",
            existing.ProfileId, sourceLabel, sourceKind, actor.Identity);

        return ToView(existing);
    }

    /// <summary>Lists the most recently updated profiles (PHI-free).</summary>
    public async Task<IReadOnlyList<ProfileView>> ListAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await context.ConnectorCapabilityProfiles
            .AsNoTracking()
            .OrderByDescending(row => row.UpdatedAt)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToView).ToList();
    }

    /// <summary>Loads one profile; throws <see cref="ClinicalNotFoundException"/> when absent.</summary>
    public async Task<ProfileView> GetAsync(string sourceKind, string sourceLabel, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.ConnectorCapabilityProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.SourceKind == sourceKind.Trim() && row.SourceLabel == sourceLabel.Trim(),
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException(
                $"No capability profile is recorded for {sourceLabel.Trim()} ({sourceKind.Trim()}); refresh it before transfers.");
        return ToView(row);
    }

    /// <summary>
    /// Pre-flight gate: refuses an operation a recorded profile does not declare. Refusal is a
    /// typed conflict — nothing has moved yet. Sources without a recorded profile are refused
    /// fail-closed (<see cref="ClinicalNotFoundException"/>): refresh the profile first.
    /// </summary>
    public async Task<ProfileView> EnsureOperationAllowedAsync(
        ClinicalActor actor,
        string sourceKind,
        string sourceLabel,
        InteropCapabilityOperation operation,
        string? sopClassUid = null,
        string? transferSyntaxUid = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await context.ConnectorCapabilityProfiles
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.SourceKind == sourceKind.Trim() && row.SourceLabel == sourceLabel.Trim(),
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ClinicalNotFoundException(
                $"No capability profile is recorded for {sourceLabel.Trim()} ({sourceKind.Trim()}); refresh it before transfers.");

        var (allowed, code, message) = InteropCapabilityRules.Check(row, operation, sopClassUid, transferSyntaxUid);
        if (!allowed)
        {
            _logger.LogWarning(
                "Capability pre-flight refused {Operation} on source {SourceLabel} ({Code}) for {Actor}",
                operation, sourceLabel, code, actor.Identity);
            throw new ClinicalConflictException(code!, message!);
        }

        return ToView(row);
    }

    private static ProfileView ToView(ConnectorCapabilityProfileRecord row) => new(
        row.ProfileId,
        row.SourceKind,
        row.SourceLabel,
        row.SdkVersion,
        row.AdapterName,
        row.AdapterVersion,
        row.SupportsQuery,
        row.SupportsRetrieve,
        row.SupportsStore,
        row.SupportsPush,
        row.SupportedSopClasses,
        row.SupportedTransferSyntaxes,
        row.Protocols,
        row.Pinned,
        row.RecordedAt,
        row.UpdatedAt);
}
