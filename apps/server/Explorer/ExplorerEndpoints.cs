using System.Globalization;
using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Persistence.Clinical;
using RadPlan.Security.Authorization;

namespace RadPlan.Server.Explorer;

/// <summary>
/// Patient/course explorer API (F2.4 T2.4.1) and object-centric deep-link resolution (T2.4.2).
/// Read-only projections of the canonical graph: list active patients (similar names stay
/// distinguishable by identifiers), build the full navigation view for one patient (courses,
/// studies, multiple series, RTSS, plans, dose, relation badges and warnings), and resolve a
/// patient-scoped object/revision link to the exact authorized revision. Every registered object
/// is reachable without re-import, either through its study/series anchor or the unfiled list.
/// Object/revision resolution additionally requires <c>plan.read</c> because it exposes revision
/// identity, hashes and provenance; no clinical state is mutated and no patient identifier is
/// written to logs or audit payloads.
/// </summary>
public static class ExplorerEndpoints
{
    public const string PatientsRoute = "/api/v1/explorer/patients";
    public const string PatientExplorerRoute = "/api/v1/explorer/patients/{patientId:guid}";
    public const string SearchRoute = "/api/v1/explorer/search";
    public const string ObjectRoute = "/api/v1/explorer/patients/{patientId:guid}/objects/{objectId:guid}";
    public const string ObjectRevisionRoute = "/api/v1/explorer/patients/{patientId:guid}/objects/{objectId:guid}/revisions/{revisionId:guid}";

    public static IEndpointRouteBuilder MapExplorerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                PatientsRoute,
                async (PatientExplorerService explorer, CancellationToken cancellationToken) =>
                    Results.Ok(await explorer.ListPatientsAsync(cancellationToken).ConfigureAwait(false)))
            .RequirePermission(PermissionKeys.PatientRead)
            .WithName("ListExplorerPatients")
            .WithTags("Explorer")
            .Produces<IReadOnlyList<ExplorerPatient>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(
                PatientExplorerRoute,
                async (Guid patientId, PatientExplorerService explorer, CancellationToken cancellationToken) =>
                {
                    try
                    {
                        return Results.Ok(await explorer.GetPatientExplorerAsync(patientId, cancellationToken).ConfigureAwait(false));
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return NotFound(exception.Message);
                    }
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .WithName("GetPatientExplorer")
            .WithTags("Explorer")
            .Produces<PatientExplorerView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Search and filters (T2.4.4): read-only search across patient identity, modality,
        //      study date range, ROI/structure-set name, plan name, approval state and source.
        //      Similar patients stay distinct because each hit carries its full identity. ----
        endpoints.MapGet(
                SearchRoute,
                async (
                    string? query,
                    string? identifier,
                    string? modality,
                    string? studyFrom,
                    string? studyTo,
                    string? roi,
                    string? plan,
                    string? approval,
                    string? source,
                    PatientExplorerService explorer,
                    CancellationToken cancellationToken) =>
                {
                    DateOnly? from = null;
                    DateOnly? to = null;
                    if (!string.IsNullOrWhiteSpace(studyFrom))
                    {
                        if (!DateOnly.TryParseExact(studyFrom.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedFrom))
                        {
                            return ValidationProblem("studyFrom", "studyFrom must be an ISO date (yyyy-MM-dd).");
                        }
                        from = parsedFrom;
                    }
                    if (!string.IsNullOrWhiteSpace(studyTo))
                    {
                        if (!DateOnly.TryParseExact(studyTo.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo))
                        {
                            return ValidationProblem("studyTo", "studyTo must be an ISO date (yyyy-MM-dd).");
                        }
                        to = parsedTo;
                    }
                    if (from is not null && to is not null && from > to)
                    {
                        return ValidationProblem("studyFrom", "studyFrom must not be after studyTo.");
                    }

                    string? normalizedApproval = null;
                    if (!string.IsNullOrWhiteSpace(approval))
                    {
                        normalizedApproval = approval.Trim().ToLowerInvariant();
                        if (normalizedApproval is not ("draft" or "in_review" or "approved" or "none"))
                        {
                            return ValidationProblem("approval", "approval must be one of: draft, in_review, approved, none.");
                        }
                    }

                    var criteria = new ExplorerSearchCriteria(
                        query,
                        identifier,
                        modality,
                        from,
                        to,
                        roi,
                        plan,
                        normalizedApproval,
                        source);
                    if (!criteria.HasAnyFilter)
                    {
                        return ValidationProblem(
                            "filters",
                            "At least one search filter is required (query, identifier, modality, studyFrom, studyTo, roi, plan, approval or source).");
                    }

                    return Results.Ok(await explorer.SearchAsync(criteria, cancellationToken).ConfigureAwait(false));
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .WithName("SearchExplorer")
            .WithTags("Explorer")
            .Produces<ExplorerSearchResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // ---- Object-centric routing (T2.4.2): resolve the object within the patient and, when no
        //      revision is pinned, its latest revision. Deep links that carry a revision pin that
        //      exact immutable revision (historical revisions included). ----
        endpoints.MapGet(
                ObjectRoute,
                async (Guid patientId, Guid objectId, PatientExplorerService explorer, CancellationToken cancellationToken) =>
                {
                    try
                    {
                        return Results.Ok(await explorer.GetObjectAsync(patientId, objectId, revisionId: null, cancellationToken).ConfigureAwait(false));
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return NotFound(exception.Message);
                    }
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("GetExplorerObject")
            .WithTags("Explorer")
            .Produces<ExplorerObjectView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(
                ObjectRevisionRoute,
                async (
                    Guid patientId,
                    Guid objectId,
                    Guid revisionId,
                    PatientExplorerService explorer,
                    CancellationToken cancellationToken) =>
                {
                    try
                    {
                        return Results.Ok(
                            await explorer.GetObjectAsync(patientId, objectId, revisionId, cancellationToken).ConfigureAwait(false));
                    }
                    catch (ClinicalNotFoundException exception)
                    {
                        return NotFound(exception.Message);
                    }
                })
            .RequirePermission(PermissionKeys.PatientRead)
            .RequirePermission(PermissionKeys.PlanRead)
            .WithName("GetExplorerObjectRevision")
            .WithTags("Explorer")
            .Produces<ExplorerObjectView>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static IResult ValidationProblem(string field, string message) => Results.Problem(
        statusCode: StatusCodes.Status400BadRequest,
        title: "Validation failed",
        detail: message,
        extensions: new Dictionary<string, object?>
        {
            ["code"] = RadPlanErrorCodes.ValidationFailed,
            ["errors"] = new Dictionary<string, object?> { [field] = new[] { message } },
        });

    private static IResult NotFound(string detail) => Results.Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Not Found",
        detail: detail,
        extensions: new Dictionary<string, object?>
        {
            ["code"] = RadPlanErrorCodes.NotFound,
            ["traceId"] = System.Diagnostics.Activity.Current?.Id ?? string.Empty,
        });
}
