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
