using System.Globalization;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Persistence.Clinical;
using RadPlan.Persistence.Workspace;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;

namespace RadPlan.Server.Workspace;

/// <summary>
/// Versioned workspace navigation state API (F2.4 T2.4.5, IF-15). <c>PUT /workspaces/{id}</c>
/// stores UI state only (selected objects, viewport positions, overlays, layouts, saved views and
/// back/forward history); it never modifies clinical objects, revisions or approvals. Writes are
/// conditional on <c>If-Match</c> carrying the snapshot ETag, with optional <c>Idempotency-Key</c>
/// so interrupted operations can be retried safely. Snapshots are isolated per authenticated user.
/// </summary>
public static class WorkspaceEndpoints
{
    public const string WorkspacesRoute = "/api/v1/workspaces";
    public const string WorkspaceRoute = "/api/v1/workspaces/{workspaceId:guid}";

    public static IEndpointRouteBuilder MapWorkspaceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                WorkspacesRoute,
                async (
                    Guid patientId,
                    string? contextKind,
                    Guid? courseId,
                    ICurrentUser currentUser,
                    WorkspaceSnapshotService workspaces,
                    CancellationToken cancellationToken) =>
                {
                    var owner = RequireOwner(currentUser);
                    return Results.Ok(await workspaces.ListForPatientAsync(patientId, owner, cancellationToken, contextKind, courseId).ConfigureAwait(false));
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("ListWorkspaces")
            .WithTags("Workspace")
            .Produces<IReadOnlyList<WorkspaceSnapshotResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(
                WorkspaceRoute,
                async (
                    Guid workspaceId,
                    HttpContext httpContext,
                    ICurrentUser currentUser,
                    WorkspaceSnapshotService workspaces,
                    CancellationToken cancellationToken) =>
                {
                    var owner = RequireOwner(currentUser);
                    try
                    {
                        var snapshot = await workspaces.GetAsync(workspaceId, owner, cancellationToken).ConfigureAwait(false);
                        if (snapshot is null) return NotFound($"Workspace {workspaceId} was not found.");
                        httpContext.Response.Headers.ETag = $"\"{snapshot.ETag}\"";
                        return Results.Ok(snapshot);
                    }
                    catch (WorkspaceOwnerMismatchException exception)
                    {
                        return Problem(StatusCodes.Status403Forbidden, RadPlanErrorCodes.Forbidden, exception.Message);
                    }
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("GetWorkspace")
            .WithTags("Workspace")
            .Produces<WorkspaceSnapshotResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapPut(
                WorkspaceRoute,
                async (
                    Guid workspaceId,
                    PutWorkspaceRequest request,
                    HttpContext httpContext,
                    ICurrentUser currentUser,
                    WorkspaceSnapshotService workspaces,
                    CancellationToken cancellationToken) =>
                {
                    var owner = RequireOwner(currentUser);
                    if (request is null)
                    {
                        return ValidationProblem("body", "A workspace snapshot request body is required.");
                    }
                    if (!TryParseIfMatch(httpContext, out var expectedVersion))
                    {
                        return Problem(
                            StatusCodes.Status428PreconditionRequired,
                            RadPlanErrorCodes.PreconditionRequired,
                            "A strong If-Match ETag (for example \"v0\" for a new workspace or the current ETag for an update) is required.");
                    }
                    if (expectedVersion != request.ExpectedSnapshotVersion)
                    {
                        return ValidationProblem(
                            "expectedSnapshotVersion",
                            "expectedSnapshotVersion must match the version in the If-Match header.");
                    }

                    var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].ToString().Trim();
                    if (string.IsNullOrWhiteSpace(idempotencyKey)) idempotencyKey = null;

                    try
                    {
                        var snapshot = await workspaces.PutAsync(
                            workspaceId,
                            owner,
                            request.PatientId,
                            expectedVersion,
                            idempotencyKey,
                            request.State,
                            cancellationToken,
                            request.StateSchemaVersion,
                            request.ContextKind,
                            request.CourseId).ConfigureAwait(false);
                        httpContext.Response.Headers.ETag = $"\"{snapshot.ETag}\"";
                        return Results.Ok(snapshot);
                    }
                    catch (WorkspaceValidationException exception)
                    {
                        return ValidationProblem(exception.Field, exception.Message);
                    }
                    catch (WorkspaceOwnerMismatchException exception)
                    {
                        return Problem(StatusCodes.Status403Forbidden, RadPlanErrorCodes.Forbidden, exception.Message);
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return NotFound(exception.Message);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        var status = exception.ProblemCode == RadPlanErrorCodes.Conflict
                            ? StatusCodes.Status409Conflict
                            : StatusCodes.Status412PreconditionFailed;
                        return Problem(status, exception.ProblemCode, exception.Message);
                    }
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("PutWorkspace")
            .WithTags("Workspace")
            .Produces<WorkspaceSnapshotResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static string RequireOwner(ICurrentUser currentUser)
    {
        var account = currentUser.Account
            ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
        return $"{account.Issuer}|{account.Subject}";
    }

    /// <summary>
    /// Accepts a strong ETag of the form <c>"v3"</c> or <c>"3"</c>. Wildcards and weak validators
    /// are refused so a stale client can never silently overwrite a newer snapshot.
    /// </summary>
    private static bool TryParseIfMatch(HttpContext httpContext, out int version)
    {
        version = -1;
        var raw = httpContext.Request.Headers.IfMatch.ToString().Trim();
        if (raw.Length < 3 || raw.StartsWith("W/", StringComparison.Ordinal) || raw.Contains('*'))
        {
            return false;
        }
        var value = raw[0] == '"' && raw[^1] == '"' ? raw[1..^1] : raw;
        if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) value = value[1..];
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version >= 0;
    }

    private static IResult ValidationProblem(string field, string message) => Problem(
        StatusCodes.Status400BadRequest,
        RadPlanErrorCodes.ValidationFailed,
        message,
        new Dictionary<string, object?> { ["errors"] = new Dictionary<string, object?> { [field] = new[] { message } } });

    private static IResult NotFound(string detail) =>
        Problem(StatusCodes.Status404NotFound, RadPlanErrorCodes.NotFound, detail);

    private static IResult Problem(int statusCode, string code, string detail, Dictionary<string, object?>? extra = null)
    {
        var extensions = new Dictionary<string, object?>
        {
            ["code"] = code,
            ["traceId"] = System.Diagnostics.Activity.Current?.Id ?? string.Empty,
        };
        if (extra is not null)
        {
            foreach (var pair in extra) extensions[pair.Key] = pair.Value;
        }
        return Results.Problem(
            statusCode: statusCode,
            title: statusCode switch
            {
                StatusCodes.Status400BadRequest => "Validation failed",
                StatusCodes.Status403Forbidden => "Forbidden",
                StatusCodes.Status404NotFound => "Not Found",
                StatusCodes.Status409Conflict => "Conflict",
                StatusCodes.Status412PreconditionFailed => "Precondition failed",
                _ => "Precondition required",
            },
            detail: detail,
            extensions: extensions);
    }
}
