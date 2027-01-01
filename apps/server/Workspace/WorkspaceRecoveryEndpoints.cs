using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;

namespace RadPlan.Server.Workspace;

/// <summary>
/// Startup workspace recovery endpoint (F2.5 T2.5.3, architecture §7, IF-15 reconciliation).
/// Reconciles committed commands, verifies referenced object revisions and patient ownership,
/// reconciles jobs and stale dependencies, and returns a sanitized UI-only state plus a recovery
/// summary. It never approves a draft, never mutates approved revisions and never publishes
/// incomplete imports.
/// </summary>
public static class WorkspaceRecoveryEndpoints
{
    public const string WorkspaceRecoveryRoute = "/api/v1/workspaces/{workspaceId:guid}/recovery";

    public static IEndpointRouteBuilder MapWorkspaceRecoveryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(
                WorkspaceRecoveryRoute,
                async (
                    Guid workspaceId,
                    ICurrentUser currentUser,
                    WorkspaceRecoveryService recovery,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var account = currentUser.Account
                        ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
                    var owner = $"{account.Issuer}|{account.Subject}";
                    var role = account.Roles.Count > 0 ? string.Join(",", account.Roles.OrderBy(role => role, StringComparer.Ordinal)) : null;
                    var actor = new ClinicalActor(owner, role, justification: "workspace startup recovery");

                    try
                    {
                        var report = await recovery.RecoverAsync(workspaceId, owner, actor, cancellationToken).ConfigureAwait(false);
                        await auditTrail.AppendAsync(
                            new AuditEventDraft
                            {
                                Action = AuditActions.WorkspaceRecoveryCompleted,
                                ActorIdentity = actor.Identity,
                                ActorRole = actor.Role,
                                Outcome = report.CanRestoreUi ? "ok" : "refused_ui_restore",
                                TargetObjectId = workspaceId.ToString(),
                                TargetRevision = report.ETag,
                                Payload = new Dictionary<string, object?>
                                {
                                    ["can_restore_ui"] = report.CanRestoreUi,
                                    ["references_reported"] = report.References.Count,
                                    ["dropped_overlays"] = report.DroppedOverlayCount,
                                    ["dropped_doses"] = report.DroppedDoseCount,
                                    ["commands_reconciled"] = report.Commands.Count,
                                    ["jobs_reconciled"] = report.Jobs.Count,
                                    ["has_draft_work"] = report.HasDraftWork,
                                },
                            },
                            cancellationToken).ConfigureAwait(false);
                        return Results.Ok(report);
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", exception.Message, RadPlanErrorCodes.NotFound);
                    }
                    catch (WorkspaceOwnerMismatchException exception)
                    {
                        return Problem(StatusCodes.Status403Forbidden, "Forbidden", exception.Message, RadPlanErrorCodes.Forbidden);
                    }
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("RecoverWorkspace")
            .WithTags("Workspace")
            .Produces<WorkspaceRecoveryReport>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static IResult Problem(int statusCode, string title, string detail, string code) =>
        Results.Problem(
            statusCode: statusCode,
            title: title,
            detail: detail,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = code,
                ["traceId"] = System.Diagnostics.Activity.Current?.Id ?? string.Empty,
            });
}
