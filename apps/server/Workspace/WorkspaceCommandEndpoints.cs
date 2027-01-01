using System.Net.Http.Headers;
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
/// Durable clinical draft edit command journal API (F2.5 T2.5.2, IF-08/IF-09 foundation, ADR-008).
/// Commands are acknowledged (200, <c>status = "committed"</c>) only after the draft revision
/// mutation, journal row and audit event commit atomically. Retrying after a crash or lost HTTP
/// response with the same <c>Idempotency-Key</c> and <c>If-Match</c> returns the already-committed
/// revision with <c>isReplay = true</c> instead of applying the edit twice. Approved revisions are
/// never editable here; conflicts return 409 with <c>currentRevisionToken</c>; leases return 423.
/// </summary>
public static class WorkspaceCommandEndpoints
{
    public const string WorkspaceCommandsRoute = "/api/v1/workspace-commands";
    public const string WorkspaceCommandRoute = "/api/v1/workspace-commands/{commandId:guid}";

    public static IEndpointRouteBuilder MapWorkspaceCommandEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(
                WorkspaceCommandsRoute,
                async Task<IResult> (
                    ExecuteWorkspaceCommandRequest request,
                    HttpContext httpContext,
                    ICurrentUser currentUser,
                    WorkspaceCommandJournalService journal,
                    ClinicalEditLeaseService leases,
                    PlanCompatibilityService compatibility,
                    IAuditTrail auditTrail,
                    Microsoft.Extensions.Configuration.IConfiguration configuration,
                    Microsoft.EntityFrameworkCore.IDbContextFactory<RadPlan.Persistence.RadPlanDbContext> contextFactory,
                    CancellationToken cancellationToken) =>
                {
                    var downtimeRefusal = await RadPlan.Server.Clinical.ClinicalDowntimeGuard
                        .RefuseWriteIfDowntimeAsync(configuration, contextFactory, "workspace_command", cancellationToken)
                        .ConfigureAwait(false);
                    if (downtimeRefusal is not null)
                    {
                        return downtimeRefusal;
                    }

                    if (request is null)
                    {
                        return ValidationProblem("body", "A command request body is required.");
                    }

                    var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].ToString().Trim();
                    if (string.IsNullOrEmpty(idempotencyKey))
                    {
                        return Problem(
                            StatusCodes.Status428PreconditionRequired,
                            "Precondition required",
                            "Durable edit commands require an Idempotency-Key header so an interrupted write can be retried without duplicating the edit.",
                            RadPlanErrorCodes.PreconditionRequired);
                    }

                    var account = currentUser.Account
                        ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
                    var actor = new ClinicalActor(
                        $"{account.Issuer}|{account.Subject}",
                        account.Roles.Count > 0 ? string.Join(",", account.Roles.OrderBy(role => role, StringComparer.Ordinal)) : null,
                        justification: request.CommandKind == WorkspaceCommandKind.DraftUpdate ? "durable draft update" : "durable draft create");

                    var ifMatchPresent = httpContext.Request.Headers.TryGetValue("If-Match", out var rawIfMatch) && !string.IsNullOrWhiteSpace(rawIfMatch);
                    var expectedToken = string.Empty;
                    if (ifMatchPresent)
                    {
                        if (!TryParseIfMatch(rawIfMatch.ToString(), out expectedToken))
                        {
                            return Problem(
                                StatusCodes.Status428PreconditionRequired,
                                "Precondition required",
                                "If-Match must carry a strong quoted ETag of the revision token (no wildcards or weak validators).",
                                RadPlanErrorCodes.PreconditionRequired);
                        }
                    }
                    else if (string.Equals(request.CommandKind, WorkspaceCommandKind.DraftUpdate, StringComparison.Ordinal))
                    {
                        return Problem(
                            StatusCodes.Status428PreconditionRequired,
                            "Precondition required",
                            "draft_update requires If-Match with the current draft revision token.",
                            RadPlanErrorCodes.PreconditionRequired);
                    }

                    try
                    {
                        // Same lease and legacy editability gates as the direct clinical endpoint.
                        var leaseCheck = await leases.EnsureWritableByAsync(actor, request.ObjectId, cancellationToken).ConfigureAwait(false);
                        if (!leaseCheck.Writable)
                        {
                            await auditTrail.AppendAsync(
                                new AuditEventDraft
                                {
                                    Action = AuditActions.ClinicalEditLeaseDenied,
                                    ActorIdentity = actor.Identity,
                                    ActorRole = actor.Role,
                                    Outcome = "denied",
                                    TargetObjectId = request.ObjectId.ToString(),
                                    Payload = new Dictionary<string, object?>
                                    {
                                        ["operation"] = "workspace_command",
                                        ["blocking_lease_id"] = leaseCheck.BlockingLeaseId?.ToString() ?? string.Empty,
                                    },
                                },
                                cancellationToken).ConfigureAwait(false);
                            return Problem(
                                StatusCodes.Status423Locked,
                                "Locked",
                                leaseCheck.Diagnostics[0].Message,
                                RadPlanErrorCodes.EditLeaseHeld,
                                new Dictionary<string, object?>
                                {
                                    ["currentHolder"] = leaseCheck.BlockingHolderIdentity,
                                    ["leaseExpiresAt"] = leaseCheck.BlockingExpiresAt?.ToString("O"),
                                });
                        }

                        if (string.Equals(request.CommandKind, WorkspaceCommandKind.DraftUpdate, StringComparison.Ordinal)
                            && request.TargetRevisionId.HasValue)
                        {
                            try
                            {
                                await compatibility.EnsureEditableAsync(request.TargetRevisionId.Value, cancellationToken).ConfigureAwait(false);
                            }
                            catch (ClinicalConflictException exception)
                            {
                                return Problem(StatusCodes.Status409Conflict, "Conflict", exception.Message, exception.ProblemCode);
                            }
                        }

                        var response = await journal.ExecuteAsync(
                            actor,
                            actor.Identity,
                            request,
                            idempotencyKey,
                            expectedToken == string.Empty ? null : expectedToken,
                            cancellationToken,
                            (context, committedRow, ct) => auditTrail.AppendAsync(
                                new AuditEventDraft
                                {
                                    Action = AuditActions.WorkspaceCommandCommitted,
                                    ActorIdentity = actor.Identity,
                                    ActorRole = actor.Role,
                                    Outcome = "ok",
                                    TargetObjectId = committedRow.ObjectId.ToString(),
                                    TargetRevision = committedRow.ResultingRevisionToken,
                                    Payload = new Dictionary<string, object?>
                                    {
                                        ["command_kind"] = committedRow.CommandKind,
                                        ["revision_no"] = committedRow.ResultingRevisionNo,
                                        ["replay"] = false,
                                    },
                                },
                                context,
                                ct)).ConfigureAwait(false);
                        httpContext.Response.Headers.ETag = $"\"{response.ResultingRevisionToken}\"";
                        return Results.Ok(response);
                    }
                    catch (WorkspaceValidationException exception)
                    {
                        return ValidationProblem(exception.Field, exception.Message);
                    }
                    catch (WorkspaceCommandRefusedException exception)
                    {
                        if (string.Equals(exception.ProblemCode, RadPlanErrorCodes.RevisionConflict, StringComparison.Ordinal))
                        {
                            await auditTrail.AppendAsync(
                                new AuditEventDraft
                                {
                                    Action = AuditActions.ClinicalRevisionConflictDenied,
                                    ActorIdentity = actor.Identity,
                                    ActorRole = actor.Role,
                                    Outcome = "conflict",
                                    TargetObjectId = request.ObjectId.ToString(),
                                    TargetRevision = exception.CurrentRevisionToken,
                                    Payload = new Dictionary<string, object?>
                                    {
                                        ["operation"] = "workspace_command",
                                        ["expected_token_present"] = true,
                                    },
                                },
                                cancellationToken).ConfigureAwait(false);
                        }
                        var extensions = new Dictionary<string, object?>();
                        if (exception.CurrentRevisionToken is not null) extensions["currentRevisionToken"] = exception.CurrentRevisionToken;
                        return Problem(
                            exception.StatusCode,
                            exception.StatusCode == StatusCodes.Status404NotFound ? "Not Found" : exception.StatusCode == StatusCodes.Status400BadRequest ? "Validation failed" : "Conflict",
                            exception.Message,
                            exception.ProblemCode,
                            extensions);
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", exception.Message, RadPlanErrorCodes.NotFound);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict", exception.Message, exception.ProblemCode);
                    }
                })
            .RequirePermission(PermissionKeys.PlanEdit)
            .WithName("ExecuteWorkspaceCommand")
            .WithTags("Workspace")
            .Produces<WorkspaceCommandResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(
                WorkspaceCommandsRoute,
                async (
                    Guid? patientId,
                    int? limit,
                    ICurrentUser currentUser,
                    WorkspaceCommandJournalService journal,
                    CancellationToken cancellationToken) =>
                {
                    var account = currentUser.Account
                        ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
                    var owner = $"{account.Issuer}|{account.Subject}";
                    var items = await journal.ListForOwnerAsync(owner, patientId, limit ?? 100, cancellationToken).ConfigureAwait(false);
                    return Results.Ok(items);
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("ListWorkspaceCommands")
            .WithTags("Workspace")
            .Produces<IReadOnlyList<WorkspaceCommandResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(
                WorkspaceCommandRoute,
                async (
                    Guid commandId,
                    ICurrentUser currentUser,
                    WorkspaceCommandJournalService journal,
                    CancellationToken cancellationToken) =>
                {
                    var account = currentUser.Account
                        ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
                    var owner = $"{account.Issuer}|{account.Subject}";
                    try
                    {
                        var item = await journal.GetAsync(commandId, owner, cancellationToken).ConfigureAwait(false);
                        if (item is null)
                        {
                            return Problem(StatusCodes.Status404NotFound, "Not Found", $"Command {commandId} was not found.", RadPlanErrorCodes.NotFound);
                        }
                        return Results.Ok(item);
                    }
                    catch (WorkspaceOwnerMismatchException exception)
                    {
                        return Problem(StatusCodes.Status403Forbidden, "Forbidden", exception.Message, RadPlanErrorCodes.Forbidden);
                    }
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("GetWorkspaceCommand")
            .WithTags("Workspace")
            .Produces<WorkspaceCommandResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static bool TryParseIfMatch(string raw, out string revisionToken)
    {
        revisionToken = string.Empty;
        if (string.IsNullOrWhiteSpace(raw) || raw.Trim() == "*") return false;
        if (!EntityTagHeaderValue.TryParse(raw.Trim(), out var etag) || etag.IsWeak || string.IsNullOrEmpty(etag.Tag)) return false;
        revisionToken = etag.Tag.Trim('"');
        return !string.IsNullOrWhiteSpace(revisionToken);
    }

    private static IResult ValidationProblem(string field, string message) => Problem(
        StatusCodes.Status400BadRequest,
        "Validation failed",
        message,
        RadPlanErrorCodes.ValidationFailed,
        new Dictionary<string, object?> { ["errors"] = new Dictionary<string, object?> { [field] = new[] { message } } });

    private static IResult Problem(
        int statusCode,
        string title,
        string detail,
        string code,
        Dictionary<string, object?>? extensions = null)
    {
        extensions ??= new Dictionary<string, object?>();
        extensions["code"] = code;
        extensions["traceId"] = System.Diagnostics.Activity.Current?.Id ?? string.Empty;
        return Results.Problem(statusCode: statusCode, title: title, detail: detail, extensions: extensions);
    }
}
