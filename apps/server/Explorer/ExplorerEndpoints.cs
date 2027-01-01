using RadPlan.Contracts.Errors;
using RadPlan.Contracts.Security;
using RadPlan.Persistence.Clinical;
using RadPlan.Security.Authorization;

namespace RadPlan.Server.Explorer;

/// <summary>
/// Patient/course explorer API (F2.4 T2.4.1). Read-only projections of the canonical graph: list
/// active patients (similar names stay distinguishable by identifiers) and build the full
/// navigation view for one patient (courses, studies, multiple series, RTSS, plans, dose,
/// relation badges and warnings). Every registered object is reachable without re-import, either
/// through its study/series anchor or the unfiled list. Gated by <c>patient.read</c>; no clinical
/// state is mutated and no patient identifier is written to logs or audit payloads.
/// </summary>
public static class ExplorerEndpoints
{
    public const string PatientsRoute = "/api/v1/explorer/patients";
    public const string PatientExplorerRoute = "/api/v1/explorer/patients/{patientId:guid}";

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
                        return Results.Problem(
                            statusCode: StatusCodes.Status404NotFound,
                            title: "Not Found",
                            detail: exception.Message,
                            extensions: new Dictionary<string, object?>
                            {
                                ["code"] = RadPlanErrorCodes.NotFound,
                                ["traceId"] = System.Diagnostics.Activity.Current?.Id ?? string.Empty,
                            });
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

        return endpoints;
    }
}
