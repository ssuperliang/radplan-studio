using System.Net.Http.Headers;
using System.Diagnostics;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Persistence.Clinical;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;

namespace RadPlan.Server.Clinical;

/// <summary>
/// Minimal clinical graph/revision API surface (F2.1 T2.1.5): read a revision (ETag = revision
/// token), conditionally update draft content (If-Match optimistic concurrency; conflict returns
/// 409 with the current token), approve (runs dependency invalidation in the same request) and
/// acquire/renew/release renewable edit leases. Authorization follows the platform permission
/// gates; every mutation constructs an explicit <see cref="ClinicalActor"/> from the authenticated
/// identity and is audited (payloads carry opaque IDs only, never patient identifiers).
/// </summary>
public static class ClinicalEndpoints
{
    public const string RevisionRoute = "/api/v1/clinical/revisions/{revisionId}";
    public const string RevisionContentRoute = "/api/v1/clinical/revisions/{revisionId}/content";
    public const string RevisionApprovalRoute = "/api/v1/clinical/revisions/{revisionId}/approval";
    public const string RevisionCompatibilityRoute = "/api/v1/clinical/revisions/{revisionId}/compatibility";
    public const string RevisionMigrationRoute = "/api/v1/clinical/revisions/{revisionId}/compatibility/migration";
    public const string ObjectEditLeaseRoute = "/api/v1/clinical/objects/{objectId}/edit-lease";
    public const string EditLeaseRenewalRoute = "/api/v1/clinical/edit-leases/{leaseId}/renewal";
    public const string EditLeaseRoute = "/api/v1/clinical/edit-leases/{leaseId}";

    public static IEndpointRouteBuilder MapClinicalEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // ---- Read path: the revision token doubles as the ETag for If-Match writes. ----
        endpoints.MapGet(
                RevisionRoute,
                async (Guid revisionId, ClinicalRevisionService revisions, CancellationToken cancellationToken) =>
                {
                    var snapshot = await revisions.GetRevisionAsync(revisionId, cancellationToken).ConfigureAwait(false);
                    return Results.Extensions.OkWithETag(ToRevisionView(snapshot), snapshot.RevisionToken);
                })
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("GetClinicalRevision")
            .WithTags("Clinical")
            .Produces<ClinicalRevisionView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Conditional write path: If-Match is mandatory (fail closed, 428), mismatch → 409
        //      with the current token; an unexpired lease held by another editor → 423. ----
        endpoints.MapPut(
                RevisionContentRoute,
                async (
                    Guid revisionId,
                    ClinicalContentUpdateRequest request,
                    HttpContext httpContext,
                    ICurrentUser currentUser,
                    ClinicalRevisionService revisions,
                    ClinicalEditLeaseService leases,
                    PlanCompatibilityService compatibility,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);

                    if (!TryParseIfMatch(httpContext, out var expectedToken))
                    {
                        return Problem(
                            StatusCodes.Status428PreconditionRequired,
                            "Precondition required",
                            detail: "A clinical content write must carry an If-Match header with the revision token " +
                                "of the revision it was based on (fail closed: two editors must never silently overwrite the same revision). " +
                                "GET the revision first and resend with If-Match set to its revisionToken.",
                            code: RadPlanErrorCodes.PreconditionRequired);
                    }

                    if (string.IsNullOrWhiteSpace(request.ContentHash))
                    {
                        return ValidationProblem("contentHash", "contentHash is required (SHA-256 hex digest of the canonical draft content).");
                    }

                    var objectId = await ResolveObjectIdAsync(revisions, revisionId, cancellationToken).ConfigureAwait(false);
                    if (objectId is null)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: $"Revision {revisionId} does not exist.", code: RadPlanErrorCodes.NotFound);
                    }

                    // Historical (legacy) revisions are read-only: never edited in place; the only
                    // sanctioned edit path is migration into a new draft revision (F2.1 T2.1.6).
                    try
                    {
                        await compatibility.EnsureEditableAsync(revisionId, cancellationToken).ConfigureAwait(false);
                    }
                    catch (InvalidOperationException exception)
                    {
                        return Problem(
                            StatusCodes.Status409Conflict, "Conflict",
                            detail: exception.Message,
                            code: RadPlanErrorCodes.LegacyRevisionReadOnly);
                    }

                    var leaseCheck = await leases.EnsureWritableByAsync(actor, objectId.Value, cancellationToken).ConfigureAwait(false);
                    if (!leaseCheck.Writable)
                    {
                        await AppendAuditAsync(
                            auditTrail, AuditActions.ClinicalEditLeaseDenied, "denied", actor,
                            targetObjectId: revisionId.ToString(), targetRevision: null,
                            new Dictionary<string, object?>
                            {
                                ["operation"] = "update_draft_content",
                                ["blocking_lease_id"] = leaseCheck.BlockingLeaseId?.ToString(),
                            },
                            cancellationToken).ConfigureAwait(false);
                        return Problem(
                            StatusCodes.Status423Locked,
                            "Locked",
                            detail: leaseCheck.Diagnostics[0].Message,
                            code: RadPlanErrorCodes.EditLeaseHeld,
                            extensions: new Dictionary<string, object?>
                            {
                                ["currentHolder"] = leaseCheck.BlockingHolderIdentity,
                                ["leaseExpiresAt"] = leaseCheck.BlockingExpiresAt?.ToString("O"),
                            });
                    }

                    var result = await revisions
                        .UpdateDraftContentAsync(actor, revisionId, request.ContentHash, expectedToken, cancellationToken)
                        .ConfigureAwait(false);

                    if (result.Outcome == DraftContentUpdateOutcome.NotFound)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: $"Revision {revisionId} does not exist.", code: RadPlanErrorCodes.NotFound);
                    }

                    if (result.Outcome == DraftContentUpdateOutcome.NotEditable)
                    {
                        return Problem(
                            StatusCodes.Status409Conflict, "Conflict",
                            detail: result.Diagnostics[0].Message,
                            code: RadPlanErrorCodes.Conflict,
                            extensions: new Dictionary<string, object?> { ["currentRevisionToken"] = result.RevisionToken });
                    }

                    if (result.Outcome == DraftContentUpdateOutcome.RevisionConflict)
                    {
                        // The overwrite was refused: audit the denial, then return 409 with the
                        // current token so the loser can rebase instead of guessing.
                        await AppendAuditAsync(
                            auditTrail, AuditActions.ClinicalRevisionConflictDenied, "conflict", actor,
                            targetObjectId: revisionId.ToString(), targetRevision: result.RevisionToken,
                            new Dictionary<string, object?> { ["expected_token_present"] = true },
                            cancellationToken).ConfigureAwait(false);
                        return Problem(
                            StatusCodes.Status409Conflict, "Revision conflict",
                            detail: result.Diagnostics[0].Message,
                            code: RadPlanErrorCodes.RevisionConflict,
                            extensions: new Dictionary<string, object?> { ["currentRevisionToken"] = result.RevisionToken });
                    }

                    await AppendAuditAsync(
                        auditTrail, AuditActions.ClinicalRevisionContentUpdated, "ok", actor,
                        targetObjectId: revisionId.ToString(), targetRevision: result.RevisionToken,
                        new Dictionary<string, object?>(), cancellationToken).ConfigureAwait(false);
                    return Results.Extensions.OkWithETag(
                        new ClinicalContentUpdateResponse(result.RevisionId, result.RevisionToken!),
                        result.RevisionToken!);
                })
            .RequirePermission(PermissionKeys.PlanEdit)
            .WithName("UpdateClinicalRevisionContent")
            .WithTags("Clinical")
            .Produces<ClinicalContentUpdateResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Approval: ApproveAsync + InvalidateOnApprovalAsync in the same request, then audit. ----
        endpoints.MapPost(
                RevisionApprovalRoute,
                async (
                    Guid revisionId,
                    ClinicalApprovalRequest? request,
                    ICurrentUser currentUser,
                    ClinicalRevisionService revisions,
                    DependencyInvalidationService invalidation,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var requestingActor = RequireActor(currentUser);
                    var actor = new ClinicalActor(requestingActor.Identity, requestingActor.Role, justification: request?.Justification);

                    try
                    {
                        var transition = await revisions.ApproveAsync(actor, revisionId, request?.Justification, cancellationToken).ConfigureAwait(false);
                        var invalidationResult = await invalidation
                            .InvalidateOnApprovalAsync(actor, revisionId, cancellationToken)
                            .ConfigureAwait(false);

                        await AppendAuditAsync(
                            auditTrail, AuditActions.ClinicalRevisionApproved, "ok", actor,
                            targetObjectId: revisionId.ToString(), targetRevision: transition.RevisionToken,
                            new Dictionary<string, object?>
                            {
                                ["stale_results"] = invalidationResult.NewlyStaleCount,
                                ["invalidation_waves"] = invalidationResult.Waves,
                            },
                            cancellationToken).ConfigureAwait(false);

                        return Results.Ok(new ClinicalApprovalResponse(
                            transition.RevisionId,
                            ClinicalEndpointModels.ToWireValue(transition.Status),
                            transition.RevisionToken,
                            invalidationResult.NewlyStaleCount,
                            invalidationResult.Waves));
                    }
                    catch (InvalidOperationException exception) when (exception.Message.Contains("does not exist", StringComparison.Ordinal))
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }
                    catch (InvalidOperationException exception) when (exception.Message.Contains("cannot be approved", StringComparison.Ordinal))
                    {
                        // Unsupported plan features still recorded in the migration manifest.
                        return Problem(StatusCodes.Status409Conflict, "Conflict", detail: exception.Message, code: RadPlanErrorCodes.UnsupportedFeaturesPending);
                    }
                    catch (InvalidOperationException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict", detail: exception.Message, code: RadPlanErrorCodes.Conflict);
                    }
                })
            .RequirePermission(PermissionKeys.PlanApprove)
            .WithName("ApproveClinicalRevision")
            .WithTags("Clinical")
            .Produces<ClinicalApprovalResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Historical plan compatibility (F2.1 T2.1.6): classification/read-only adapter. ----
        endpoints.MapGet(
                RevisionCompatibilityRoute,
                async (
                    Guid revisionId,
                    PlanCompatibilityService compatibility,
                    CancellationToken cancellationToken) =>
                {
                    var report = await compatibility.DescribeRevisionAsync(revisionId, cancellationToken).ConfigureAwait(false);
                    return Results.Ok(ToCompatibilityView(report));
                })
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("GetClinicalRevisionCompatibility")
            .WithTags("Clinical")
            .Produces<ClinicalCompatibilityView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Historical plan migration adapter: legacy → new draft revision under the current
        //      schema; the manifest records the source, schema marker and unsupported features. ----
        endpoints.MapPost(
                RevisionMigrationRoute,
                async (
                    Guid revisionId,
                    ClinicalMigrationRequest request,
                    ICurrentUser currentUser,
                    PlanCompatibilityService compatibility,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = new ClinicalActor(RequireActor(currentUser).Identity, justification: request.Justification);

                    if (string.IsNullOrWhiteSpace(request.ContentHash))
                    {
                        return ValidationProblem("contentHash", "contentHash is required (SHA-256 hex digest of the migrated canonical content).");
                    }

                    PlanMigrationResult result;
                    try
                    {
                        result = await compatibility
                            .MigrateLegacyPlanAsync(
                                actor,
                                revisionId,
                                request.ContentHash,
                                (request.UnsupportedFeatures ?? [])
                                    .Select(feature => new UnsupportedFeatureReport(feature.FeatureCode, feature.Detail))
                                    .ToList(),
                                request.Justification,
                                request.IdempotencyKey,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (InvalidOperationException exception) when (exception.Message.Contains("does not exist", StringComparison.Ordinal))
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }
                    catch (ArgumentException exception)
                    {
                        return ValidationProblem("unsupportedFeatures", exception.Message);
                    }

                    if (result.Outcome == PlanMigrationOutcome.NotLegacy)
                    {
                        return Problem(
                            StatusCodes.Status409Conflict, "Conflict",
                            detail: result.Diagnostics[0].Message,
                            code: RadPlanErrorCodes.Conflict);
                    }

                    await AppendAuditAsync(
                        auditTrail, AuditActions.ClinicalPlanMigrationRecorded, "ok", actor,
                        targetObjectId: result.RevisionId.ToString(), targetRevision: result.RevisionToken,
                        new Dictionary<string, object?>
                        {
                            ["source_revision_id"] = revisionId.ToString(),
                            ["unsupported_feature_count"] = (request.UnsupportedFeatures ?? []).Count,
                            ["idempotent_replay"] = result.Outcome == PlanMigrationOutcome.IdempotentReplay,
                        },
                        cancellationToken).ConfigureAwait(false);

                    return Results.Ok(new ClinicalMigrationResponse(
                        revisionId,
                        result.RevisionId,
                        result.RevisionNo!.Value,
                        result.RevisionToken!,
                        result.Diagnostics.Select(diagnostic => diagnostic.ToString()).ToList()));
                })
            .RequirePermission(PermissionKeys.PlanEdit)
            .WithName("MigrateHistoricalClinicalRevision")
            .WithTags("Clinical")
            .Produces<ClinicalMigrationResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Edit-lease read: current lease state of an object (null when none is held). ----
        endpoints.MapGet(
                ObjectEditLeaseRoute,
                async (Guid objectId, ClinicalEditLeaseService leases, CancellationToken cancellationToken) =>
                {
                    var state = await leases.GetStateAsync(objectId, cancellationToken).ConfigureAwait(false);
                    return state is null
                        ? Results.NoContent()
                        : Results.Ok(new ClinicalEditLeaseView(
                            state.LeaseId!.Value, state.ObjectId, state.HolderIdentity!, state.AcquiredAt!.Value, state.ExpiresAt!.Value, state.RenewCount));
                })
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("GetClinicalEditLease")
            .WithTags("Clinical")
            .Produces<ClinicalEditLeaseView>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Edit-lease acquisition: mutual exclusion against unexpired leases of other actors. ----
        endpoints.MapPost(
                ObjectEditLeaseRoute,
                async (
                    Guid objectId,
                    ClinicalEditLeaseRequest? request,
                    ICurrentUser currentUser,
                    ClinicalEditLeaseService leases,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    LeaseAcquisitionResult result;
                    try
                    {
                        result = await leases.AcquireAsync(actor, objectId, request?.TtlSeconds, cancellationToken).ConfigureAwait(false);
                    }
                    catch (InvalidOperationException exception) when (exception.Message.Contains("does not exist", StringComparison.Ordinal))
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }

                    if (result.Outcome == LeaseAcquisitionOutcome.HeldByOther)
                    {
                        await AppendAuditAsync(
                            auditTrail, AuditActions.ClinicalEditLeaseDenied, "denied", actor,
                            targetObjectId: objectId.ToString(), targetRevision: null,
                            new Dictionary<string, object?> { ["operation"] = "acquire" },
                            cancellationToken).ConfigureAwait(false);
                        return Problem(
                            StatusCodes.Status423Locked, "Locked",
                            detail: result.Diagnostics[0].Message,
                            code: RadPlanErrorCodes.EditLeaseHeld,
                            extensions: new Dictionary<string, object?>
                            {
                                ["currentHolder"] = result.HolderIdentity,
                                ["leaseExpiresAt"] = result.ExpiresAt?.ToString("O"),
                            });
                    }

                    await AppendAuditAsync(
                        auditTrail, AuditActions.ClinicalEditLeaseAcquired, "ok", actor,
                        targetObjectId: objectId.ToString(), targetRevision: null,
                        new Dictionary<string, object?>
                        {
                            ["lease_id"] = result.LeaseId?.ToString(),
                            ["outcome"] = ClinicalEndpointModels.ToWireValue(result.Outcome),
                        },
                        cancellationToken).ConfigureAwait(false);
                    return Results.Ok(new ClinicalEditLeaseResponse(
                        result.LeaseId!.Value, objectId, result.ExpiresAt!.Value, ClinicalEndpointModels.ToWireValue(result.Outcome)));
                })
            .RequirePermission(PermissionKeys.PlanEdit)
            .WithName("AcquireClinicalEditLease")
            .WithTags("Clinical")
            .Produces<ClinicalEditLeaseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status423Locked)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Edit-lease renewal: holder-only; expired leases must be re-acquired. ----
        endpoints.MapPost(
                EditLeaseRenewalRoute,
                async (
                    Guid leaseId,
                    ClinicalEditLeaseRequest? request,
                    ICurrentUser currentUser,
                    ClinicalEditLeaseService leases,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    var result = await leases.RenewAsync(actor, leaseId, request?.TtlSeconds, cancellationToken).ConfigureAwait(false);

                    switch (result.Outcome)
                    {
                        case LeaseRenewalOutcome.NotFound:
                            return Problem(StatusCodes.Status404NotFound, "Not Found", detail: $"Edit lease {leaseId} does not exist.", code: RadPlanErrorCodes.NotFound);
                        case LeaseRenewalOutcome.Expired:
                            return Problem(
                                StatusCodes.Status409Conflict, "Conflict",
                                detail: result.Diagnostics[0].Message,
                                code: RadPlanErrorCodes.EditLeaseExpired);
                        case LeaseRenewalOutcome.NotHolder:
                            return Problem(
                                StatusCodes.Status409Conflict, "Conflict",
                                detail: result.Diagnostics[0].Message,
                                code: RadPlanErrorCodes.EditLeaseNotHeld);
                    }

                    await AppendAuditAsync(
                        auditTrail, AuditActions.ClinicalEditLeaseAcquired, "ok", actor,
                        targetObjectId: null, targetRevision: null,
                        new Dictionary<string, object?>
                        {
                            ["lease_id"] = leaseId.ToString(),
                            ["outcome"] = "renewed",
                        },
                        cancellationToken).ConfigureAwait(false);
                    return Results.Ok(new ClinicalEditLeaseResponse(
                        result.LeaseId!.Value, result.ObjectId, result.ExpiresAt!.Value, "renewed"));
                })
            .RequirePermission(PermissionKeys.PlanEdit)
            .WithName("RenewClinicalEditLease")
            .WithTags("Clinical")
            .Produces<ClinicalEditLeaseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Edit-lease release: holder-only delete. ----
        endpoints.MapDelete(
                EditLeaseRoute,
                async (
                    Guid leaseId,
                    ICurrentUser currentUser,
                    ClinicalEditLeaseService leases,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    var result = await leases.ReleaseAsync(actor, leaseId, cancellationToken).ConfigureAwait(false);

                    if (result.Outcome == LeaseReleaseOutcome.NotFound)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: $"Edit lease {leaseId} does not exist.", code: RadPlanErrorCodes.NotFound);
                    }

                    if (result.Outcome == LeaseReleaseOutcome.NotHolder)
                    {
                        return Problem(
                            StatusCodes.Status409Conflict, "Conflict",
                            detail: result.Diagnostics[0].Message,
                            code: RadPlanErrorCodes.EditLeaseNotHeld);
                    }

                    await AppendAuditAsync(
                        auditTrail, AuditActions.ClinicalEditLeaseReleased, "ok", actor,
                        targetObjectId: null, targetRevision: null,
                        new Dictionary<string, object?> { ["lease_id"] = leaseId.ToString() },
                        cancellationToken).ConfigureAwait(false);
                    return Results.NoContent();
                })
            .RequirePermission(PermissionKeys.PlanEdit)
            .WithName("ReleaseClinicalEditLease")
            .WithTags("Clinical")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static ClinicalRevisionView ToRevisionView(RevisionSnapshot snapshot) => new(
        snapshot.RevisionId,
        snapshot.ObjectId,
        snapshot.RevisionNo,
        ClinicalEndpointModels.ToWireValue(snapshot.Status),
        snapshot.ContentHash,
        snapshot.ProvenanceManifestHash,
        snapshot.RevisionToken,
        snapshot.Provenance
            .Select(entry => new ClinicalProvenanceEntryView(
                entry.ProvenanceId,
                ClinicalEndpointModels.ToWireValue(entry.EntryType),
                entry.ExternalReference,
                entry.ReferencedRevisionId,
                entry.ArtifactSha256,
                entry.Detail))
            .ToList());

    private static ClinicalCompatibilityView ToCompatibilityView(RevisionCompatibilityReport report) => new(
        report.RevisionId,
        report.ObjectId,
        ClinicalEndpointModels.ToWireValue(report.Status),
        report.ContentSchemaVersion,
        report.IsLegacy,
        report.ReadOnly,
        report.UnsupportedFeatures
            .Select(feature => new UnsupportedFeatureView(feature.FeatureCode, feature.Detail))
            .ToList());

    private static async Task<Guid?> ResolveObjectIdAsync(ClinicalRevisionService revisions, Guid revisionId, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await revisions.GetRevisionAsync(revisionId, cancellationToken).ConfigureAwait(false);
            return snapshot.ObjectId;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static ClinicalActor RequireActor(ICurrentUser currentUser)
    {
        var account = currentUser.Account
            ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
        var role = account.Roles.Count > 0
            ? string.Join(",", account.Roles.OrderBy(role => role, StringComparer.Ordinal))
            : null;
        return new ClinicalActor($"{account.Issuer}|{account.Subject}", role);
    }

    /// <summary>
    /// Parses the If-Match header into a revision token. Fail closed: missing/malformed headers
    /// return false (→ 428); a wildcard or weak validator is not accepted because a clinical
    /// write must be pinned to the exact revision it was based on.
    /// </summary>
    private static bool TryParseIfMatch(HttpContext httpContext, out string revisionToken)
    {
        revisionToken = string.Empty;
        var raw = httpContext.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(raw) || raw.Trim() == "*")
        {
            return false;
        }

        if (!EntityTagHeaderValue.TryParse(raw.Trim(), out var etag) || etag.IsWeak || string.IsNullOrEmpty(etag.Tag))
        {
            return false;
        }

        // EntityTagHeaderValue.Tag keeps the surrounding quotes; the stored token is bare.
        revisionToken = etag.Tag.Trim('"');
        return !string.IsNullOrWhiteSpace(revisionToken);
    }

    private static IResult Problem(
        int statusCode,
        string title,
        string detail,
        string code,
        Dictionary<string, object?>? extensions = null) =>
        Results.Problem(
            statusCode: statusCode,
            title: title,
            detail: detail,
            extensions: MergeExtensions(code, extensions));

    private static IResult ValidationProblem(string field, string message) =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Validation failed",
            detail: message,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = RadPlanErrorCodes.ValidationFailed,
                ["errors"] = new Dictionary<string, object?> { [field] = new[] { message } },
            });

    private static Dictionary<string, object?> MergeExtensions(string code, Dictionary<string, object?>? extensions)
    {
        var merged = new Dictionary<string, object?> { ["code"] = code };
        if (extensions is not null)
        {
            foreach (var pair in extensions)
            {
                merged[pair.Key] = pair.Value;
            }
        }

        return merged;
    }

    // Audit appends are fail closed on the trail side: an append failure aborts the response with
    // an actionable problem. For conflicts/lease denials no mutation has happened yet; for
    // content updates and approvals the clinical state is committed and remains valid (approved
    // rows are immutable), and the operator can correlate via traceId.
    private static Task AppendAuditAsync(
        IAuditTrail auditTrail,
        string action,
        string outcome,
        ClinicalActor actor,
        string? targetObjectId,
        string? targetRevision,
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
                TargetRevision = targetRevision,
                Justification = actor.Justification,
                Payload = payload,
            },
            cancellationToken);
}

/// <summary>ETag helper for revision-token responses.</summary>
public static class ClinicalEndpointResultsExtensions
{
    /// <summary>200 with an ETag header carrying the quoted revision token (the If-Match value).</summary>
    public static IResult OkWithETag<T>(this IResultExtensions _, T payload, string revisionToken) =>
        new OkWithETagResult<T>(payload, revisionToken);

    private sealed class OkWithETagResult<T>(T payload, string revisionToken) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.ETag = new EntityTagHeaderValue($"\"{revisionToken}\"").ToString();
            await Results.Ok(payload).ExecuteAsync(httpContext).ConfigureAwait(false);
        }
    }
}
