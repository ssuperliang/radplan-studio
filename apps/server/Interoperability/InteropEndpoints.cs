namespace RadPlan.Server.Interoperability;

using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;

/// <summary>
/// Interoperability contract endpoints (F2.3 T2.3.3, TPS-FR-144): machine-readable capability
/// profiles recorded from connector declarations, plus the pre-flight verification gate. All
/// endpoints are gated by <c>plan.import</c> — the interoperability permission (planner +
/// physicist; admins hold no clinical/interop permissions by repository invariant).
/// </summary>
public static class InteropEndpoints
{
    private const string ProfilesRoute = "/api/v1/interoperability/capability-profiles";
    private const string RefreshRoute = "/api/v1/interoperability/capability-profiles/refresh";
    private const string VerifyRoute = "/api/v1/interoperability/capability-profiles/verify";

    public static IEndpointRouteBuilder MapInteropEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                ProfilesRoute,
                async (
                    ICurrentUser currentUser,
                    ConnectorCapabilityProfileService profiles,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    var rows = await profiles.ListAsync(200, cancellationToken);
                    return Results.Ok(new
                    {
                        profiles = rows.Select(row => new
                        {
                            profileId = row.ProfileId,
                            sourceKind = row.SourceKind,
                            sourceLabel = row.SourceLabel,
                            sdkVersion = row.SdkVersion,
                            adapterName = row.AdapterName,
                            adapterVersion = row.AdapterVersion,
                            supportsQuery = row.SupportsQuery,
                            supportsRetrieve = row.SupportsRetrieve,
                            supportsStore = row.SupportsStore,
                            supportsPush = row.SupportsPush,
                            supportedSopClasses = row.SupportedSopClasses,
                            supportedTransferSyntaxes = row.SupportedTransferSyntaxes,
                            protocols = row.Protocols,
                            pinned = row.Pinned,
                            recordedAt = row.RecordedAt,
                            updatedAt = row.UpdatedAt,
                        }),
                    });
                })
            .RequirePermission(PermissionKeys.PlanImport);

        endpoints.MapPost(
                RefreshRoute,
                async (
                    RefreshProfileRequest? request,
                    ICurrentUser currentUser,
                    ConnectorCapabilityProfileService profiles,
                    InteropConnectorRegistry registry,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    if (request is null || string.IsNullOrWhiteSpace(request.SourceKind) || string.IsNullOrWhiteSpace(request.SourceLabel))
                    {
                        return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                            detail: "sourceKind and sourceLabel are required.", code: RadPlanErrorCodes.ValidationFailed);
                    }

                    var source = registry.TryResolve(request.SourceKind, request.SourceLabel);
                    if (source is null)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found",
                            detail: $"No interoperability source is wired for {request.SourceLabel} ({request.SourceKind}).",
                            code: RadPlanErrorCodes.NotFound);
                    }

                    try
                    {
                        var capabilities = await source.Connector.GetCapabilitiesAsync(cancellationToken);
                        var view = await profiles.RecordAsync(actor, new ConnectorCapabilityProfileService.ProfileRefreshRequest(
                            request.SourceKind,
                            request.SourceLabel,
                            capabilities.SdkVersion ?? ConnectorSdkContracts.Version,
                            capabilities.Provenance?.AdapterName ?? "unknown",
                            capabilities.Provenance?.AdapterVersion ?? "unknown",
                            capabilities.SupportsQuery,
                            capabilities.SupportsRetrieve,
                            capabilities.SupportsStore,
                            capabilities.SupportsPush,
                            capabilities.SupportedSopClasses,
                            capabilities.SupportedTransferSyntaxes,
                            capabilities.Protocols,
                            Pinned: source.Config.Pinned,
                            AcknowledgePinnedChange: request.AcknowledgePinnedRefresh));

                        await AppendAuditAsync(
                            auditTrail, AuditActions.InteropProfileRefreshed, "ok", actor,
                            targetObjectId: view.ProfileId.ToString(),
                            new Dictionary<string, object?>
                            {
                                ["sourceKind"] = view.SourceKind,
                                ["sourceLabel"] = view.SourceLabel,
                                ["sdkVersion"] = view.SdkVersion,
                                ["pinned"] = view.Pinned,
                            }, cancellationToken);

                        return Results.Ok(new
                        {
                            profileId = view.ProfileId,
                            sourceKind = view.SourceKind,
                            sourceLabel = view.SourceLabel,
                            sdkVersion = view.SdkVersion,
                            adapterName = view.AdapterName,
                            adapterVersion = view.AdapterVersion,
                            supportsQuery = view.SupportsQuery,
                            supportsRetrieve = view.SupportsRetrieve,
                            supportsStore = view.SupportsStore,
                            supportsPush = view.SupportsPush,
                            supportedSopClasses = view.SupportedSopClasses,
                            supportedTransferSyntaxes = view.SupportedTransferSyntaxes,
                            protocols = view.Protocols,
                            pinned = view.Pinned,
                            recordedAt = view.RecordedAt,
                            updatedAt = view.UpdatedAt,
                        });
                    }
                    catch (ClinicalConflictException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: exception.Message, code: exception.ProblemCode);
                    }
                })
            .RequirePermission(PermissionKeys.PlanImport);

        endpoints.MapPost(
                VerifyRoute,
                async (
                    VerifyCapabilityRequest? request,
                    ICurrentUser currentUser,
                    ConnectorCapabilityProfileService profiles,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    if (request is null
                        || string.IsNullOrWhiteSpace(request.SourceKind)
                        || string.IsNullOrWhiteSpace(request.SourceLabel)
                        || string.IsNullOrWhiteSpace(request.Operation))
                    {
                        return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                            detail: "sourceKind, sourceLabel and operation are required.", code: RadPlanErrorCodes.ValidationFailed);
                    }

                    if (!Enum.TryParse<InteropCapabilityOperation>(request.Operation, ignoreCase: true, out var operation))
                    {
                        return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                            detail: "operation must be one of: discover, query, retrieve, store, push.",
                            code: RadPlanErrorCodes.ValidationFailed);
                    }

                    try
                    {
                        await profiles.EnsureOperationAllowedAsync(
                            actor, request.SourceKind, request.SourceLabel, operation,
                            request.SopClassUid, request.TransferSyntaxUid, cancellationToken);
                        return Results.Ok(new { allowed = true, sourceLabel = request.SourceLabel, operation = request.Operation });
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found",
                            detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        // TPS-FR-144 acceptance: unsupported features are refused BEFORE transfer,
                        // and the refusal itself is auditable (failure containment).
                        await AppendAuditAsync(
                            auditTrail, AuditActions.InteropCapabilityRefused, "refused", actor,
                            targetObjectId: $"{request.SourceKind}:{request.SourceLabel}",
                            new Dictionary<string, object?>
                            {
                                ["operation"] = request.Operation,
                                ["code"] = exception.ProblemCode,
                            }, cancellationToken);

                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: exception.Message, code: exception.ProblemCode);
                    }
                })
            .RequirePermission(PermissionKeys.PlanImport);

        return endpoints;
    }

    internal sealed record RefreshProfileRequest(string SourceKind, string SourceLabel, bool AcknowledgePinnedRefresh = false);

    internal sealed record VerifyCapabilityRequest(
        string SourceKind,
        string SourceLabel,
        string Operation,
        string? SopClassUid,
        string? TransferSyntaxUid);

    private static ClinicalActor RequireActor(ICurrentUser currentUser)
    {
        var account = currentUser.Account
            ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
        var role = account.Roles.Count > 0
            ? string.Join(",", account.Roles.OrderBy(role => role, StringComparer.Ordinal))
            : null;
        return new ClinicalActor($"{account.Issuer}|{account.Subject}", role, justification: "interoperability contract operation");
    }

    private static IResult Problem(int statusCode, string title, string? detail = null, string? code = null) =>
        Results.Problem(statusCode: statusCode, title: title, detail: detail, extensions: code is null
            ? null
            : new Dictionary<string, object?> { ["code"] = code });

    private static Task AppendAuditAsync(
        IAuditTrail auditTrail,
        string action,
        string outcome,
        ClinicalActor actor,
        string? targetObjectId,
        Dictionary<string, object?> payload,
        CancellationToken cancellationToken) =>
        auditTrail.AppendAsync(
            new AuditEventDraft
            {
                Action = action,
                ActorIdentity = actor.Identity,
                ActorRole = actor.Role,
                Outcome = outcome,
                TargetObjectId = targetObjectId,
                TargetRevision = null,
                Justification = actor.Justification,
                Payload = payload,
            },
            cancellationToken);
}
