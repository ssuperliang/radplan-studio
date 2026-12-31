using RadPlan.Audit;
using RadPlan.Connectors.DicomCommon;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using RadPlan.Persistence.Clinical;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;

namespace RadPlan.Server.Import;

/// <summary>
/// Minimal staged import API (F2.2 T2.2.4): stage parsed-on-server DICOM bytes into quarantine,
/// run identity matching and reference resolution, read batch status/progress for the import UI
/// (T2.2.5), preview the publish and atomically publish complete batches into the canonical graph.
/// Authorization follows the platform permission gates (<see cref="PermissionKeys.PlanImport"/>);
/// every mutation is audited with opaque IDs only. Publish refusals are typed 409 problems: the
/// acceptance red line — incomplete references stay flagged and non-releasable — is enforced
/// server-side before any mutation.
/// </summary>
public static class ImportEndpoints
{
    public const string StagingRoute = "/api/v1/import/staging";
    public const string BatchListRoute = "/api/v1/import/staging/batches";
    public const string BatchRoute = "/api/v1/import/staging/batches/{batchId}";
    public const string BatchResolutionRoute = "/api/v1/import/staging/batches/{batchId}/resolution";
    public const string BatchPreviewRoute = "/api/v1/import/staging/batches/{batchId}/preview";
    public const string BatchPublishRoute = "/api/v1/import/staging/batches/{batchId}/publish";

    public static IEndpointRouteBuilder MapImportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // ---- Staging: server-side parse of the submitted Part 10 bytes; malformed DICOM is
        //      quarantined (not a 400) — only transport-level validation fails the request. ----
        endpoints.MapPost(
                StagingRoute,
                async (
                    ImportStageRequest request,
                    ICurrentUser currentUser,
                    ImportStagingService staging,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);

                    if (request is null)
                    {
                        return ValidationProblem("request", "A staging request body is required.");
                    }

                    if (!ImportEndpointModels.TryNormalizeSourceKind(request.SourceKind, out var sourceKind))
                    {
                        return ValidationProblem("sourceKind", "sourceKind must be one of: folder, dimse, dicomweb, custom-api.");
                    }

                    if (request.Instances is null || request.Instances.Count == 0)
                    {
                        return ValidationProblem("instances", "At least one instance payload is required.");
                    }

                    if (request.Instances.Count > ImportEndpointModels.MaxInstancesPerRequest)
                    {
                        return ValidationProblem("instances", $"A staging request accepts at most {ImportEndpointModels.MaxInstancesPerRequest} instances.");
                    }

                    var drafts = new List<StagedInstanceDraft>(request.Instances.Count);
                    var parser = new DicomInstanceParser();
                    var connectorKind = ImportEndpointModels.ToConnectorKind(sourceKind);
                    foreach (var payload in request.Instances)
                    {
                        if (payload is null || string.IsNullOrWhiteSpace(payload.ContentBase64))
                        {
                            return ValidationProblem("instances.contentBase64", "Every instance must carry base64-encoded DICOM Part 10 bytes.");
                        }

                        byte[] bytes;
                        try
                        {
                            bytes = Convert.FromBase64String(payload.ContentBase64);
                        }
                        catch (FormatException)
                        {
                            return ValidationProblem("instances.contentBase64", "instances.contentBase64 is not valid base64.");
                        }

                        if (bytes.Length == 0)
                        {
                            return ValidationProblem("instances.contentBase64", "instances.contentBase64 decodes to an empty payload.");
                        }

                        if (bytes.Length > ImportEndpointModels.MaxInstanceBytes)
                        {
                            return ValidationProblem("instances.contentBase64", $"A single instance may not exceed {ImportEndpointModels.MaxInstanceBytes} bytes.");
                        }

                        var header = parser.Parse(Guid.NewGuid().ToString(), connectorKind, payload.SourceLocation, bytes);
                        drafts.Add(ToDraft(header));
                    }

                    StageResult result;
                    try
                    {
                        result = await staging
                            .StageAsync(actor, sourceKind, request.SourceLabel, drafts, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (InvalidOperationException exception)
                    {
                        return ValidationProblem("instances", exception.Message);
                    }

                    await AppendAuditAsync(
                        auditTrail, AuditActions.ImportStaged, "ok", actor,
                        targetObjectId: result.BatchId.ToString(),
                        new Dictionary<string, object?>
                        {
                            ["source_kind"] = sourceKind,
                            ["staged"] = result.Staged,
                            ["duplicates_absorbed"] = result.DuplicatesAbsorbed,
                            ["collisions"] = result.Collisions,
                        },
                        cancellationToken).ConfigureAwait(false);
                    return Results.Ok(new ImportStageWire(
                        result.BatchId,
                        ImportEndpointModels.ToWireValue(result.Status),
                        result.Staged,
                        result.DuplicatesAbsorbed,
                        result.Collisions,
                        result.Diagnostics.Select(d => d.ToString()).ToList()));
                })
            .RequirePermission(PermissionKeys.PlanImport)
            .WithName("StageImportInstances")
            .WithTags("Import")
            .Produces<ImportStageWire>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Resolution: identity matching + reference evaluation; recomputes the state machine. ----
        endpoints.MapPost(
                BatchResolutionRoute,
                async (
                    Guid batchId,
                    ICurrentUser currentUser,
                    ImportStagingService staging,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    ResolutionResult result;
                    try
                    {
                        result = await staging.ResolveAsync(actor, batchId, cancellationToken).ConfigureAwait(false);
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict", detail: exception.Message, code: exception.ProblemCode);
                    }

                    await AppendAuditAsync(
                        auditTrail, AuditActions.ImportResolutionRun, "ok", actor,
                        targetObjectId: batchId.ToString(),
                        new Dictionary<string, object?>
                        {
                            ["resolved"] = result.Resolved,
                            ["status"] = ImportEndpointModels.ToWireValue(result.Status),
                        },
                        cancellationToken).ConfigureAwait(false);
                    return Results.Ok(new ImportResolutionWire(
                        result.BatchId,
                        ImportEndpointModels.ToWireValue(result.Status),
                        result.Resolved,
                        result.Diagnostics.Select(d => d.ToString()).ToList()));
                })
            .RequirePermission(PermissionKeys.PlanImport)
            .WithName("RunImportResolution")
            .WithTags("Import")
            .Produces<ImportResolutionWire>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Status/progress data for the import UI (T2.2.5): batch rollup + per-instance states. ----
        endpoints.MapGet(
                BatchListRoute,
                async (int? limit, ImportStagingService staging, CancellationToken cancellationToken) =>
                {
                    try
                    {
                        var batches = await staging.ListBatchesAsync(limit ?? 20, cancellationToken).ConfigureAwait(false);
                        return Results.Ok(batches.Select(ImportEndpointModels.ToView).ToList());
                    }
                    catch (ArgumentOutOfRangeException exception)
                    {
                        return ValidationProblem("limit", exception.Message);
                    }
                })
            .RequirePermission(PermissionKeys.PlanImport)
            .WithName("ListImportBatches")
            .WithTags("Import")
            .Produces<List<ImportBatchStatusView>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(
                BatchRoute,
                async (Guid batchId, ImportStagingService staging, CancellationToken cancellationToken) =>
                {
                    try
                    {
                        var batch = await staging.GetBatchAsync(batchId, cancellationToken).ConfigureAwait(false);
                        return Results.Ok(ImportEndpointModels.ToView(batch));
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }
                })
            .RequirePermission(PermissionKeys.PlanImport)
            .WithName("GetImportBatch")
            .WithTags("Import")
            .Produces<ImportBatchStatusView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Preview: read-only publish projection; reports exactly what publish would do. ----
        endpoints.MapGet(
                BatchPreviewRoute,
                async (
                    Guid batchId,
                    Guid? instanceId,
                    ImportPublishService publish,
                    CancellationToken cancellationToken) =>
                {
                    IReadOnlyList<Guid>? instanceIds = instanceId is null ? null : [instanceId.Value];
                    try
                    {
                        var preview = await publish.PreviewAsync(batchId, instanceIds, cancellationToken).ConfigureAwait(false);
                        return Results.Ok(ToWire(preview));
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }
                })
            .RequirePermission(PermissionKeys.PlanImport)
            .WithName("PreviewImportPublish")
            .WithTags("Import")
            .Produces<ImportPreviewWire>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Publish: the atomic, red-line-guarded release. A refusal is a typed 409 problem
        //      carrying the refusal details; the flagged instances stay exactly as they were. ----
        endpoints.MapPost(
                BatchPublishRoute,
                async (
                    Guid batchId,
                    ImportPublishRequest? request,
                    ICurrentUser currentUser,
                    ImportPublishService publish,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    ImportPublishResult result;
                    try
                    {
                        result = await publish
                            .PublishAsync(actor, batchId, request?.InstanceIds, request?.IdempotencyKey, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found", detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict", detail: exception.Message, code: exception.ProblemCode);
                    }

                    if (!result.Published)
                    {
                        // Red line surfaced by type: the flagged instances remain non-releasable
                        // and nothing was mutated.
                        await AppendAuditAsync(
                            auditTrail, AuditActions.ImportPublishRefused, "refused", actor,
                            targetObjectId: batchId.ToString(),
                            new Dictionary<string, object?>
                            {
                                ["refusal_count"] = result.Refusals.Count,
                            },
                            cancellationToken).ConfigureAwait(false);
                        return Problem(
                            StatusCodes.Status409Conflict,
                            "Import publish refused",
                            detail: $"{result.Refusals.Count} staged instance(s) are not releasable; only instances in state 'complete' can be published.",
                            code: RadPlanErrorCodes.ImportPublishRefused,
                            extensions: new Dictionary<string, object?>
                            {
                                ["refusals"] = result.Refusals
                                    .Select(refusal => new Dictionary<string, object?>
                                    {
                                        ["stagedInstanceId"] = refusal.StagedInstanceId,
                                        ["objectState"] = ImportEndpointModels.ToWireValue(refusal.ObjectState),
                                        ["reason"] = refusal.Reason,
                                    })
                                    .ToList(),
                            });
                    }

                    await AppendAuditAsync(
                        auditTrail, AuditActions.ImportPublished, "ok", actor,
                        targetObjectId: batchId.ToString(),
                        new Dictionary<string, object?>
                        {
                            ["object_count"] = result.Objects.Count,
                            ["idempotent_replay"] = result.Replayed,
                            ["idempotency_key_present"] = !string.IsNullOrWhiteSpace(request?.IdempotencyKey),
                        },
                        cancellationToken).ConfigureAwait(false);
                    return Results.Ok(ToWire(result));
                })
            .RequirePermission(PermissionKeys.PlanImport)
            .WithName("PublishImportBatch")
            .WithTags("Import")
            .Produces<ImportPublishWire>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static StagedInstanceDraft ToDraft(DicomInstanceHeader header) => new(
        header.SourceLocation,
        header.StudyInstanceUid,
        header.SeriesInstanceUid,
        header.SopInstanceUid,
        header.SopClassUid,
        header.Modality,
        header.TransferSyntaxUid,
        header.FrameOfReferenceUid,
        header.PatientId,
        header.PatientIdIssuer,
        header.PatientName,
        header.PatientBirthDate,
        header.PatientSex,
        header.InstanceNumber,
        header.ReferencedSopInstanceUids,
        header.ByteLength,
        header.ChecksumSha256,
        header.Diagnostics.Select(d => new StagedDiagnostic(d.Code, d.Message)).ToList());

    private static ImportPreviewWire ToWire(ImportPreviewResult preview) => new(
        preview.BatchId,
        ImportEndpointModels.ToWireValue(preview.Status),
        preview.Publishable,
        preview.Items.Select(item => new ImportPreviewItemWire(
            item.StagedInstanceId,
            ImportEndpointModels.ToWireValue(item.ObjectState),
            item.IdentityOutcome,
            item.Publishable,
            item.PlannedObjectKind,
            item.PlannedObjectUid,
            item.Diagnostics.Select(d => d.ToString()).ToList())).ToList());

    private static ImportPublishWire ToWire(ImportPublishResult result) => new(
        result.BatchId,
        result.Published,
        result.Replayed,
        result.Objects.Select(view => new ImportObjectWire(
            view.Kind, view.DicomUid, view.ObjectId, view.RevisionId, view.RevisionNo, view.RevisionToken)).ToList(),
        result.Diagnostics.Select(d => d.ToString()).ToList());

    private static ClinicalActor RequireActor(ICurrentUser currentUser)
    {
        var account = currentUser.Account
            ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
        var role = account.Roles.Count > 0
            ? string.Join(",", account.Roles.OrderBy(role => role, StringComparer.Ordinal))
            : null;
        return new ClinicalActor($"{account.Issuer}|{account.Subject}", role);
    }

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
}

/// <summary>Wire view of the read-only publish preview.</summary>
public sealed record ImportPreviewWire(
    Guid BatchId,
    string Status,
    bool Publishable,
    IReadOnlyList<ImportPreviewItemWire> Items);

/// <summary>Wire view of one preview line.</summary>
public sealed record ImportPreviewItemWire(
    Guid StagedInstanceId,
    string ObjectState,
    string IdentityOutcome,
    bool Publishable,
    string? PlannedObjectKind,
    string? PlannedObjectUid,
    IReadOnlyList<string> Diagnostics);

/// <summary>Wire view of a successful publish (objects created with their revision tokens).</summary>
public sealed record ImportPublishWire(
    Guid BatchId,
    bool Published,
    bool Replayed,
    IReadOnlyList<ImportObjectWire> Objects,
    IReadOnlyList<string> Diagnostics);

/// <summary>Wire view of one published canonical object.</summary>
public sealed record ImportObjectWire(
    string Kind,
    string? DicomUid,
    Guid ObjectId,
    Guid RevisionId,
    int RevisionNo,
    string RevisionToken);
