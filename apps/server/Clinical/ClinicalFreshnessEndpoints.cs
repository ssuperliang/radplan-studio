using Microsoft.EntityFrameworkCore;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using RadPlan.Security.Authorization;

namespace RadPlan.Server.Clinical;

public sealed record ClinicalModeResponse(
    string Mode,
    bool ReadOnly,
    bool CanApprove,
    bool CanEditDrafts,
    bool CanReadApproved,
    bool OperatorDowntimeReadOnly,
    bool DatabaseReachable,
    DateTimeOffset CheckedAt,
    string Reason);

/// <summary>
/// Freshness and clinical downtime-mode endpoints (F2.5 T2.5.4, TPS-FR-006/009/010/188).
/// Clients re-verify cached revision references before displaying or approving them as current.
/// </summary>
public static class ClinicalFreshnessEndpoints
{
    public const string ClinicalModeRoute = "/api/v1/clinical/mode";
    public const string RevisionsFreshnessRoute = "/api/v1/clinical/revisions/freshness";

    public static IEndpointRouteBuilder MapClinicalFreshnessEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                ClinicalModeRoute,
                async (
                    IConfiguration configuration,
                    IDbContextFactory<RadPlanDbContext> contextFactory,
                    CancellationToken cancellationToken) =>
                {
                    var operatorReadOnly = ClinicalDowntimeGuard.IsOperatorReadOnly(configuration);
                    var reachable = await ClinicalDowntimeGuard.CanConnectDatabaseAsync(contextFactory, cancellationToken).ConfigureAwait(false);
                    var readOnly = operatorReadOnly || !reachable;
                    var mode = readOnly ? ClinicalDowntimeGuard.ModeDowntimeReadOnly : ClinicalDowntimeGuard.ModeNormal;
                    var reason = operatorReadOnly
                        ? "Operator-enabled clinical downtime read-only mode is active (Clinical:DowntimeReadOnly=true)."
                        : !reachable
                            ? "PostgreSQL store is unreachable; clinical writes and approvals are refused fail-closed while available persisted reads may still be served."
                            : "Authoritative clinical store is reachable and downtime read-only mode is not active.";
                    return Results.Ok(new ClinicalModeResponse(
                        mode,
                        ReadOnly: readOnly,
                        CanApprove: !readOnly,
                        CanEditDrafts: !readOnly,
                        CanReadApproved: true,
                        OperatorDowntimeReadOnly: operatorReadOnly,
                        DatabaseReachable: reachable,
                        CheckedAt: DateTimeOffset.UtcNow,
                        Reason: reason));
                })
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("GetClinicalMode")
            .WithTags("Clinical")
            .Produces<ClinicalModeResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapPost(
                RevisionsFreshnessRoute,
                async (
                    RevisionFreshnessQueryRequest request,
                    IConfiguration configuration,
                    IDbContextFactory<RadPlanDbContext> contextFactory,
                    ClinicalRevisionFreshnessService freshness,
                    CancellationToken cancellationToken) =>
                {
                    if (request?.Items is null)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status400BadRequest,
                            title: "Validation failed",
                            detail: "Request body must supply an items array (empty array is allowed).",
                            extensions: new Dictionary<string, object?> { ["code"] = RadPlanErrorCodes.ValidationFailed });
                    }

                    IReadOnlyList<RevisionFreshnessItemResult> items;
                    try
                    {
                        items = await freshness.EvaluateAsync(request.Items, cancellationToken).ConfigureAwait(false);
                    }
                    catch (ArgumentException exception)
                    {
                        return Results.Problem(
                            statusCode: StatusCodes.Status400BadRequest,
                            title: "Validation failed",
                            detail: exception.Message,
                            extensions: new Dictionary<string, object?> { ["code"] = RadPlanErrorCodes.ValidationFailed });
                    }

                    var reachable = await ClinicalDowntimeGuard.CanConnectDatabaseAsync(contextFactory, cancellationToken).ConfigureAwait(false);
                    var readOnly = ClinicalDowntimeGuard.IsOperatorReadOnly(configuration) || !reachable;
                    return Results.Ok(new RevisionFreshnessResponse(
                        CheckedAt: DateTimeOffset.UtcNow,
                        Mode: readOnly ? ClinicalDowntimeGuard.ModeDowntimeReadOnly : ClinicalDowntimeGuard.ModeNormal,
                        DatabaseReachable: reachable,
                        Items: items));
                })
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("CheckRevisionFreshness")
            .WithTags("Clinical")
            .Produces<RevisionFreshnessResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }
}
