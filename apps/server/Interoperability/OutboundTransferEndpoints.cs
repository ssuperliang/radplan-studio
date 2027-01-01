namespace RadPlan.Server.Interoperability;

using System.Security.Cryptography;
using System.Text;
using RadPlan.Audit;
using RadPlan.Connectors.DicomCommon;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using RadPlan.Persistence;
using RadPlan.Persistence.Clinical;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;

/// <summary>
/// Outbound transfer journal endpoints (F2.3 T2.3.4, TPS-FR-146): record, drive, retry and
/// reconcile clinical data pushes with durable receipts. All endpoints are gated by
/// <c>plan.import</c>. The red lines are enforced in code, not by convention:
/// <list type="bullet">
/// <item>Delivered is only reachable from a matching destination receipt (TPS-FR-142).</item>
/// <item>Bytes are never pushed without server-side SHA-256 verification against the journal
/// (fail-closed; a mismatch refuses the attempt without consuming it).</item>
/// <item>Driving a transfer is gated by the RECORDED capability profile (T2.3.3) — the reviewed
/// source of truth — not by an ad-hoc live capability declaration.</item>
/// <item>Reconciliation derives a fresh receipt from the destination itself (connector
/// verification query) and refuses when the destination cannot be queried; an operator-typed
/// receipt in the request body never moves a row to Delivered. A reason-only request can flag a
/// row for manual reconciliation but never settles it.</item>
/// <item>Retries are operator-triggered and bounded; nothing in the journal is ever deleted.</item>
/// </list>
/// </summary>
public static class OutboundTransferEndpoints
{
    private const string RoutePrefix = "/api/v1/interoperability/outbound-transfers";

    public static IEndpointRouteBuilder MapOutboundTransferEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                RoutePrefix,
                async (
                    int? limit,
                    string? destinationLabel,
                    OutboundTransferJournalService journal,
                    CancellationToken cancellationToken) =>
                {
                    var rows = await journal.ListAsync(limit ?? 50, destinationLabel, cancellationToken);
                    return Results.Ok(new { transfers = rows.Select(ToJson) });
                })
            .RequirePermission(PermissionKeys.PlanImport);

        endpoints.MapPost(
                RoutePrefix,
                async (
                    CreateTransferRequest? request,
                    ICurrentUser currentUser,
                    OutboundTransferJournalService journal,
                    ImportStagingService staging,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    if (request is null
                        || string.IsNullOrWhiteSpace(request.DestinationKind)
                        || string.IsNullOrWhiteSpace(request.DestinationLabel)
                        || string.IsNullOrWhiteSpace(request.IdempotencyKey)
                        || request.PayloadRefs is null
                        || request.PayloadRefs.Count == 0)
                    {
                        return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                            detail: "destinationKind, destinationLabel, idempotencyKey and a non-empty payloadRefs list are required.",
                            code: RadPlanErrorCodes.ValidationFailed);
                    }

                    // When the transfer exports from a staged batch, every payload checksum must
                    // match a server-recorded staging checksum (checksums are never client claims
                    // when the server holds the authoritative value).
                    if (request.StagedBatchId is { } batchId)
                    {
                        RadPlan.Persistence.Clinical.ImportBatchView batch;
                        try
                        {
                            batch = await staging.GetBatchAsync(batchId, cancellationToken);
                        }
                        catch (ClinicalNotFoundException exception)
                        {
                            return Problem(StatusCodes.Status404NotFound, "Not Found",
                                detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                        }

                        var recorded = batch.Instances
                            .Select(instance => instance.ChecksumSha256)
                            .ToHashSet(StringComparer.Ordinal);
                        var unmatched = request.PayloadRefs
                            .Where(reference => !recorded.Contains(reference.ChecksumSha256))
                            .Select(reference => reference.SourceId)
                            .ToList();
                        if (unmatched.Count > 0)
                        {
                            return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                                detail: $"Payload checksums not found in staged batch {batchId}: {string.Join(", ", unmatched)}.",
                                code: RadPlanErrorCodes.OutboundChecksumMismatch);
                        }
                    }

                    var payloadRefs = request.PayloadRefs.Select(reference =>
                        new OutboundPayloadRef(reference.SourceId, reference.ChecksumSha256, reference.ByteLength)).ToList();

                    try
                    {
                        var (view, created) = await journal.CreateAsync(actor, new OutboundTransferJournalService.TransferCreateRequest(
                            request.DestinationKind, request.DestinationLabel, request.IdempotencyKey,
                            payloadRefs, request.StagedBatchId, request.MaxAttempts ?? 3), cancellationToken);

                        if (created)
                        {
                            await AppendAuditAsync(auditTrail, AuditActions.OutboundTransferRecorded, "ok", actor,
                                targetObjectId: view.TransferId.ToString(),
                                payload: new Dictionary<string, object?>
                                {
                                    ["destinationKind"] = view.DestinationKind,
                                    ["destinationLabel"] = view.DestinationLabel,
                                    ["payloadCount"] = view.PayloadRefs.Count,
                                    ["stagedBatchId"] = view.StagedBatchId,
                                }, cancellationToken);
                        }

                        return created
                            ? Results.Created($"{RoutePrefix}/{view.TransferId}", ToJson(view))
                            : Results.Ok(ToJson(view)); // idempotent replay: existing entry, never re-queued
                    }
                    catch (ClinicalConflictException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: exception.Message, code: exception.ProblemCode);
                    }
                    catch (InvalidOperationException exception)
                    {
                        return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                            detail: exception.Message, code: RadPlanErrorCodes.ValidationFailed);
                    }
                })
            .RequirePermission(PermissionKeys.PlanImport);

        endpoints.MapPost(
                RoutePrefix + "/{id:guid}/attempt",
                async (
                    Guid id,
                    AttemptTransferRequest? request,
                    ICurrentUser currentUser,
                    OutboundTransferJournalService journal,
                    ConnectorCapabilityProfileService profiles,
                    InteropConnectorRegistry registry,
                    TimeProvider timeProvider,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    if (request?.Objects is null || request.Objects.Count == 0)
                    {
                        return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                            detail: "objects (sourceId + base64 bytes) are required to drive an attempt.",
                            code: RadPlanErrorCodes.ValidationFailed);
                    }

                    if (request.Objects.Any(item => item is null
                            || string.IsNullOrWhiteSpace(item.SourceId)
                            || string.IsNullOrWhiteSpace(item.BytesBase64))
                        || request.Objects.Select(item => item.SourceId).Distinct(StringComparer.Ordinal).Count() != request.Objects.Count)
                    {
                        return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                            detail: "every object requires a unique sourceId and non-empty base64 bytes.",
                            code: RadPlanErrorCodes.ValidationFailed);
                    }

                    OutboundTransferJournalService.TransferView view;
                    try
                    {
                        view = await journal.GetAsync(id, cancellationToken);
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found",
                            detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }

                    // Resolve the destination and its declared capabilities first: an unwired
                    // destination or an undeclared push is refused before any byte is examined.
                    var destination = registry.TryResolve(view.DestinationKind, view.DestinationLabel);
                    if (destination is null)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found",
                            detail: $"No interoperability destination is wired for {view.DestinationLabel} ({view.DestinationKind}).",
                            code: RadPlanErrorCodes.NotFound);
                    }

                    // Capability gate uses the RECORDED capability profile (T2.3.3) as the single
                    // source of truth: the profile is built from declared capabilities by an
                    // explicit refresh and carries pinned evidence. An operation the profile does
                    // not declare is refused before any byte is examined; no recorded profile
                    // fails closed (404 — refresh the profile first).
                    try
                    {
                        await profiles.EnsureOperationAllowedAsync(
                            actor, view.DestinationKind, view.DestinationLabel,
                            InteropCapabilityOperation.Push, cancellationToken: cancellationToken);
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found",
                            detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        var code = exception.ProblemCode == RadPlanErrorCodes.CapabilityOperationRefused
                            ? RadPlanErrorCodes.OutboundPushUnsupported
                            : exception.ProblemCode;
                        await AppendAuditAsync(auditTrail, AuditActions.OutboundFailed, "refused", actor,
                            targetObjectId: id.ToString(),
                            payload: new Dictionary<string, object?>
                            {
                                ["reason"] = code,
                                ["destinationKind"] = view.DestinationKind,
                            }, cancellationToken);
                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: exception.Message, code: code);
                    }

                    // Server-side verification BEFORE anything is pushed: the request bytes are
                    // hashed here and compared against the journal. A mismatch refuses the attempt
                    // without consuming one of its bounded retries (fail-closed).
                    var mismatches = new List<string>();
                    var payloads = new List<DicomImportPayload>(request.Objects.Count);
                    var observedObjects = new Dictionary<string, OutboundObjectIdentity>(StringComparer.Ordinal);
                    var parser = new DicomInstanceParser();
                    foreach (var (item, reference) in JoinBySourceId(request.Objects, view.PayloadRefs, mismatches))
                    {
                        byte[] bytes;
                        try
                        {
                            bytes = Convert.FromBase64String(item.BytesBase64);
                        }
                        catch (FormatException)
                        {
                            return Problem(StatusCodes.Status400BadRequest, "Bad Request",
                                detail: $"Object {item.SourceId} does not carry valid base64 bytes.",
                                code: RadPlanErrorCodes.ValidationFailed);
                        }

                        var checksum = ToHex(SHA256.HashData(bytes));
                        if (!string.Equals(checksum, reference.ChecksumSha256, StringComparison.Ordinal)
                            || bytes.LongLength != reference.ByteLength)
                        {
                            mismatches.Add(reference.SourceId);
                            continue;
                        }

                        // The verified bytes are parsed here (never a caller claim): the header
                        // feeds the SOP class / transfer syntax pre-flight and records the object
                        // identity needed later for destination verification.
                        var header = parser.Parse(reference.SourceId, destination.Connector.Kind, sourceLocation: null, bytes);
                        payloads.Add(new DicomImportPayload(reference.SourceId, bytes, header));
                        if (!string.IsNullOrWhiteSpace(header.StudyInstanceUid)
                            && !string.IsNullOrWhiteSpace(header.SeriesInstanceUid)
                            && !string.IsNullOrWhiteSpace(header.SopInstanceUid))
                        {
                            observedObjects[reference.SourceId] = new OutboundObjectIdentity(
                                header.StudyInstanceUid, header.SeriesInstanceUid, header.SopInstanceUid);
                        }
                    }

                    if (mismatches.Count > 0)
                    {
                        await AppendAuditAsync(auditTrail, AuditActions.OutboundFailed, "refused", actor,
                            targetObjectId: id.ToString(),
                            payload: new Dictionary<string, object?>
                            {
                                ["reason"] = RadPlanErrorCodes.OutboundChecksumMismatch,
                                ["mismatchingSourceIds"] = mismatches,
                            }, cancellationToken);
                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: $"Server-side checksum verification failed for {string.Join(", ", mismatches)}; nothing was pushed.",
                            code: RadPlanErrorCodes.OutboundChecksumMismatch);
                    }

                    // Per-object SOP class / transfer syntax pre-flight against the recorded
                    // profile (identities server-parsed from the verified bytes). An undeclared
                    // class or syntax is refused before StartAttempt consumes an attempt.
                    var distinctClasses = payloads
                        .Where(payload => payload.Header is not null
                            && (!string.IsNullOrWhiteSpace(payload.Header.SopClassUid)
                                || !string.IsNullOrWhiteSpace(payload.Header.TransferSyntaxUid)))
                        .Select(payload => (payload.Header!.SopClassUid, payload.Header.TransferSyntaxUid))
                        .Distinct()
                        .ToList();
                    foreach (var (sopClassUid, transferSyntaxUid) in distinctClasses)
                    {
                        try
                        {
                            await profiles.EnsureOperationAllowedAsync(
                                actor, view.DestinationKind, view.DestinationLabel,
                                InteropCapabilityOperation.Push, sopClassUid, transferSyntaxUid, cancellationToken);
                        }
                        catch (ClinicalNotFoundException exception)
                        {
                            return Problem(StatusCodes.Status404NotFound, "Not Found",
                                detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                        }
                        catch (ClinicalConflictException exception)
                        {
                            await AppendAuditAsync(auditTrail, AuditActions.OutboundFailed, "refused", actor,
                                targetObjectId: id.ToString(),
                                payload: new Dictionary<string, object?>
                                {
                                    ["reason"] = exception.ProblemCode,
                                    ["destinationKind"] = view.DestinationKind,
                                    ["sopClassUid"] = sopClassUid,
                                    ["transferSyntaxUid"] = transferSyntaxUid,
                                }, cancellationToken);
                            return Problem(StatusCodes.Status409Conflict, "Conflict",
                                detail: exception.Message, code: exception.ProblemCode);
                        }
                    }

                    try
                    {
                        view = await journal.StartAttemptAsync(actor, id, observedObjects, cancellationToken);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: exception.Message, code: exception.ProblemCode);
                    }

                    await AppendAuditAsync(auditTrail, AuditActions.OutboundAttemptStarted, "ok", actor,
                        targetObjectId: id.ToString(),
                        payload: new Dictionary<string, object?>
                        {
                            ["destinationKind"] = view.DestinationKind,
                            ["destinationLabel"] = view.DestinationLabel,
                            ["payloadCount"] = payloads.Count,
                        }, cancellationToken);

                    try
                    {
                        var result = await destination.Connector.ImportAsync(
                            new DicomImportRequest(payloads), cancellationToken);
                        var receipt = new OutboundReceipt(
                            result.OperationId,
                            timeProvider.GetUtcNow(),
                            result.AcceptedSourceIds,
                            result.RejectedSourceIds);
                        view = await journal.MarkFromReceiptAsync(actor, id, receipt, cancellationToken);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: exception.Message, code: exception.ProblemCode);
                    }
                    catch (OperationCanceledException)
                    {
                        // The caller's token is cancelled (client disconnect / abort): the failure
                        // bookkeeping and its audit trail must NOT be cancelled with it, otherwise
                        // the row would stay InFlight forever.
                        view = await journal.MarkFailedAsync(actor, id, "outbound.cancelled",
                            "The push was cancelled before a receipt arrived.", CancellationToken.None);
                    }
                    catch (Exception exception) when (exception is not ClinicalConflictException)
                    {
                        view = await journal.MarkFailedAsync(actor, id, "outbound.push_error",
                            exception.Message, CancellationToken.None);
                    }

                    await AppendAuditAsync(
                        auditTrail,
                        view.State is OutboundTransferState.Delivered
                            ? AuditActions.OutboundDelivered
                            : AuditActions.OutboundFailed,
                        view.State is OutboundTransferState.Delivered ? "ok" : "failed",
                        actor,
                        targetObjectId: id.ToString(),
                        payload: new Dictionary<string, object?>
                        {
                            ["state"] = view.State.ToString(),
                            ["lastErrorCode"] = view.LastErrorCode,
                            ["operationId"] = view.Receipt?.OperationId,
                        }, CancellationToken.None);

                    return Results.Ok(ToJson(view));
                })
            .RequirePermission(PermissionKeys.PlanImport);

        endpoints.MapPost(
                RoutePrefix + "/{id:guid}/retry",
                async (
                    Guid id,
                    ICurrentUser currentUser,
                    OutboundTransferJournalService journal,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    try
                    {
                        var view = await journal.RetryAsync(actor, id, cancellationToken);
                        await AppendAuditAsync(auditTrail, AuditActions.OutboundRetried, "ok", actor,
                            targetObjectId: id.ToString(),
                            payload: new Dictionary<string, object?>
                            {
                                ["attemptCount"] = view.AttemptCount,
                                ["maxAttempts"] = view.MaxAttempts,
                            }, cancellationToken);
                        return Results.Ok(ToJson(view));
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found",
                            detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: exception.Message, code: exception.ProblemCode);
                    }
                })
            .RequirePermission(PermissionKeys.PlanImport);

        endpoints.MapPost(
                RoutePrefix + "/{id:guid}/reconcile",
                async (
                    Guid id,
                    ReconcileTransferRequest? request,
                    ICurrentUser currentUser,
                    OutboundTransferJournalService journal,
                    InteropConnectorRegistry registry,
                    TimeProvider timeProvider,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var actor = RequireActor(currentUser);
                    var reason = request?.Reason;

                    OutboundTransferJournalService.TransferView view;
                    try
                    {
                        view = await journal.GetAsync(id, cancellationToken);
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return Problem(StatusCodes.Status404NotFound, "Not Found",
                            detail: exception.Message, code: RadPlanErrorCodes.NotFound);
                    }

                    // Reconciliation derives a FRESH receipt from the destination itself: the
                    // connector is asked which pushed objects it currently holds. An operator-typed
                    // receipt in the request body is not part of the contract — it can never move
                    // a row to Delivered (TPS-FR-142). Only a reason-only request may FLAG a row
                    // for manual reconciliation (which never settles it either).
                    var destination = registry.TryResolve(view.DestinationKind, view.DestinationLabel);
                    var verificationConnector = destination?.Connector as ITransferVerificationConnector;
                    var canVerify = verificationConnector is not null
                        && view.PayloadRefs.Count > 0
                        && view.PayloadRefs.All(reference => reference.HasObjectIdentity);

                    if (!canVerify)
                    {
                        if (!string.IsNullOrWhiteSpace(reason))
                        {
                            return await FlagForReconciliationAsync(id, reason!, actor, journal, auditTrail, cancellationToken);
                        }

                        var detail = destination is null
                            ? $"No interoperability destination is wired for {view.DestinationLabel} ({view.DestinationKind}); reconciliation cannot query it. Supply a reason to flag the transfer for manual reconciliation."
                            : $"Destination {view.DestinationLabel} ({view.DestinationKind}) cannot verify pushed objects (the connector supports no destination verification, or the journal holds no server-observed object identities). Supply a reason to flag the transfer for manual reconciliation.";
                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: detail,
                            code: RadPlanErrorCodes.OutboundVerificationUnsupported);
                    }

                    TransferVerificationResult verification;
                    try
                    {
                        verification = await verificationConnector!.VerifyTransferAsync(
                            new TransferVerificationRequest(view.PayloadRefs
                                .Select(reference => new TransferObjectKey(
                                    reference.SourceId,
                                    reference.StudyInstanceUid!,
                                    reference.SeriesInstanceUid!,
                                    reference.SopInstanceUid!))
                                .ToList()),
                            cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception exception) when (exception is ConnectorException)
                    {
                        if (!string.IsNullOrWhiteSpace(reason))
                        {
                            return await FlagForReconciliationAsync(id, reason!, actor, journal, auditTrail, cancellationToken);
                        }

                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: $"Destination verification for {view.DestinationLabel} failed: {exception.Message}",
                            code: RadPlanErrorCodes.OutboundVerificationUnavailable);
                    }

                    // Fail-closed: only source ids the destination proved present are accepted;
                    // everything else counts as rejected (absence of evidence is not delivery).
                    var present = new HashSet<string>(verification.PresentSourceIds, StringComparer.Ordinal);
                    var accepted = view.PayloadRefs
                        .Where(reference => present.Contains(reference.SourceId))
                        .Select(reference => reference.SourceId)
                        .ToList();
                    var rejected = view.PayloadRefs
                        .Where(reference => !present.Contains(reference.SourceId))
                        .Select(reference => reference.SourceId)
                        .ToList();

                    if (view.State is OutboundTransferState.Delivered)
                    {
                        if (rejected.Count == 0)
                        {
                            return Results.Ok(ToJson(view)); // still fully held by the destination
                        }

                        return await FlagForReconciliationAsync(
                            id,
                            string.IsNullOrWhiteSpace(reason)
                                ? $"Destination verification no longer finds: {string.Join(", ", rejected)}."
                                : reason!,
                            actor, journal, auditTrail, cancellationToken);
                    }

                    var receipt = new OutboundReceipt(
                        verification.VerificationId,
                        timeProvider.GetUtcNow(),
                        accepted,
                        rejected);
                    try
                    {
                        view = await journal.ReconcileFromVerificationAsync(actor, id, receipt, cancellationToken);
                    }
                    catch (ClinicalConflictException exception)
                    {
                        return Problem(StatusCodes.Status409Conflict, "Conflict",
                            detail: exception.Message, code: exception.ProblemCode);
                    }

                    await AppendAuditAsync(
                        auditTrail,
                        view.State is OutboundTransferState.Delivered
                            ? AuditActions.OutboundDelivered
                            : AuditActions.OutboundFailed,
                        view.State is OutboundTransferState.Delivered ? "ok" : "failed",
                        actor,
                        targetObjectId: id.ToString(),
                        payload: new Dictionary<string, object?>
                        {
                            ["state"] = view.State.ToString(),
                            ["settledFromReceipt"] = true,
                            ["receiptSource"] = "destination_verification",
                            ["verificationId"] = verification.VerificationId,
                            ["acceptedSourceIds"] = accepted,
                            ["rejectedSourceIds"] = rejected,
                            ["reason"] = reason,
                        }, cancellationToken);
                    return Results.Ok(ToJson(view));
                })
            .RequirePermission(PermissionKeys.PlanImport);

        return endpoints;
    }

    internal sealed record CreateTransferRequest(
        string DestinationKind,
        string DestinationLabel,
        string IdempotencyKey,
        List<OutboundPayloadRefDto> PayloadRefs,
        Guid? StagedBatchId,
        int? MaxAttempts);

    internal sealed record OutboundPayloadRefDto(string SourceId, string ChecksumSha256, long ByteLength);

    internal sealed record AttemptObjectDto(string SourceId, string BytesBase64);

    internal sealed record AttemptTransferRequest(List<AttemptObjectDto> Objects);

    internal sealed record ReconcileTransferRequest(string? Reason);

    private static IEnumerable<(AttemptObjectDto Item, OutboundPayloadRef Reference)> JoinBySourceId(
        List<AttemptObjectDto> objects,
        IReadOnlyList<OutboundPayloadRef> references,
        List<string> unmatched)
    {
        var bySourceId = references.ToDictionary(reference => reference.SourceId, StringComparer.Ordinal);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in objects)
        {
            if (!bySourceId.TryGetValue(item.SourceId, out var reference))
            {
                unmatched.Add(item.SourceId);
                continue;
            }

            matched.Add(item.SourceId);
            yield return (item, reference);
        }

        unmatched.AddRange(references.Select(reference => reference.SourceId).Where(sourceId => !matched.Contains(sourceId)));
    }

    private static string ToHex(byte[] hash)
    {
        var builder = new StringBuilder(hash.Length * 2);
        foreach (var value in hash)
        {
            builder.Append(value.ToString("x2"));
        }

        return builder.ToString();
    }

    private static object ToJson(OutboundTransferJournalService.TransferView view) => new
    {
        transferId = view.TransferId,
        destinationKind = view.DestinationKind,
        destinationLabel = view.DestinationLabel,
        idempotencyKey = view.IdempotencyKey,
        payloadRefs = view.PayloadRefs.Select(reference => new
        {
            sourceId = reference.SourceId,
            checksumSha256 = reference.ChecksumSha256,
            byteLength = reference.ByteLength,
        }),
        stagedBatchId = view.StagedBatchId,
        state = view.State.ToString(),
        attemptCount = view.AttemptCount,
        maxAttempts = view.MaxAttempts,
        receipt = view.Receipt is null ? null : new
        {
            operationId = view.Receipt.OperationId,
            receivedAt = view.Receipt.ReceivedAt,
            acceptedSourceIds = view.Receipt.AcceptedSourceIds,
            rejectedSourceIds = view.Receipt.RejectedSourceIds,
        },
        lastErrorCode = view.LastErrorCode,
        lastErrorMessage = view.LastErrorMessage,
        lastAttemptAt = view.LastAttemptAt,
        deliveredAt = view.DeliveredAt,
        createdAt = view.CreatedAt,
        updatedAt = view.UpdatedAt,
    };

    private static ClinicalActor RequireActor(ICurrentUser currentUser)
    {
        var account = currentUser.Account
            ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
        var role = account.Roles.Count > 0
            ? string.Join(",", account.Roles.OrderBy(role => role, StringComparer.Ordinal))
            : null;
        return new ClinicalActor($"{account.Issuer}|{account.Subject}", role, justification: "outbound transfer operation");
    }

    private static IResult Problem(int statusCode, string title, string? detail = null, string? code = null) =>
        Results.Problem(statusCode: statusCode, title: title, detail: detail, extensions: code is null
            ? null
            : new Dictionary<string, object?> { ["code"] = code });

    private static async Task<IResult> FlagForReconciliationAsync(
        Guid id,
        string reason,
        ClinicalActor actor,
        OutboundTransferJournalService journal,
        IAuditTrail auditTrail,
        CancellationToken cancellationToken)
    {
        try
        {
            var view = await journal.FlagNeedsReconciliationAsync(actor, id, reason, cancellationToken);
            await AppendAuditAsync(auditTrail, AuditActions.OutboundReconciliationFlagged, "ok", actor,
                targetObjectId: id.ToString(),
                payload: new Dictionary<string, object?>
                {
                    ["state"] = view.State.ToString(),
                    ["settledFromReceipt"] = false,
                    ["reason"] = reason,
                }, cancellationToken);
            return Results.Ok(ToJson(view));
        }
        catch (ClinicalConflictException exception)
        {
            return Problem(StatusCodes.Status409Conflict, "Conflict",
                detail: exception.Message, code: exception.ProblemCode);
        }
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
}
