using Microsoft.EntityFrameworkCore;
using RadPlan.Contracts.Errors;
using RadPlan.Persistence;

namespace RadPlan.Server.Clinical;

/// <summary>
/// Safe read-only downtime guard (F2.5 T2.5.4, TPS-FR-188, operations-backup-restore.md §4).
/// Operator-enabled <c>Clinical:DowntimeReadOnly</c> or an unreachable PostgreSQL store forces
/// clinical plan/draft mutations and edit-lease acquisition to refuse with 503 and code
/// <c>clinical_downtime_read_only</c>. Approved state is never mutated or approximated during
/// downtime; read-only endpoints continue to serve persisted approved data.
/// </summary>
public static class ClinicalDowntimeGuard
{
    public const string ConfigurationKey = "Clinical:DowntimeReadOnly";
    public const string ModeNormal = "normal";
    public const string ModeDowntimeReadOnly = "downtime_read_only";

    public static bool IsOperatorReadOnly(IConfiguration configuration) =>
        configuration.GetValue<bool>(ConfigurationKey);

    public static async Task<bool> CanConnectDatabaseAsync(
        IDbContextFactory<RadPlanDbContext> contextFactory,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            return await context.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public static async Task<string> GetEffectiveModeAsync(
        IConfiguration configuration,
        IDbContextFactory<RadPlanDbContext> contextFactory,
        CancellationToken cancellationToken)
    {
        if (IsOperatorReadOnly(configuration))
        {
            return ModeDowntimeReadOnly;
        }
        var reachable = await CanConnectDatabaseAsync(contextFactory, cancellationToken).ConfigureAwait(false);
        return reachable ? ModeNormal : ModeDowntimeReadOnly;
    }

    public static async Task<IResult?> RefuseWriteIfDowntimeAsync(
        IConfiguration configuration,
        IDbContextFactory<RadPlanDbContext> contextFactory,
        string attemptedOperation,
        CancellationToken cancellationToken)
    {
        var operatorReadOnly = IsOperatorReadOnly(configuration);
        if (operatorReadOnly)
        {
            return Refusal("Operator-enabled clinical downtime read-only mode is active (Clinical:DowntimeReadOnly=true).", attemptedOperation, databaseReachable: null);
        }

        var reachable = await CanConnectDatabaseAsync(contextFactory, cancellationToken).ConfigureAwait(false);
        if (!reachable)
        {
            return Refusal("The authoritative PostgreSQL store is unreachable; clinical downtime read-only mode is enforced fail-closed.", attemptedOperation, databaseReachable: false);
        }

        return null;
    }

    private static IResult Refusal(string reason, string attemptedOperation, bool? databaseReachable)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["code"] = RadPlanErrorCodes.ClinicalDowntimeReadOnly,
            ["mode"] = ModeDowntimeReadOnly,
            ["attemptedOperation"] = attemptedOperation,
            ["action"] = "Continue read-only review of explicitly verified approved revisions or work offline without approving; retry clinical mutations only after mode returns normal and freshness is re-verified.",
        };
        if (databaseReachable.HasValue)
        {
            extensions["databaseReachable"] = databaseReachable.Value;
        }
        return Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Clinical downtime read-only mode",
            detail: $"{reason} Operation '{attemptedOperation}' was refused before any mutation or approval ran; nothing was queued and no approved revision was changed.",
            extensions: extensions);
    }
}
