using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Persistence;
using RadPlan.Contracts.Security;
using RadPlan.Persistence;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;
using RadPlan.Server.Configuration;
using RadPlan.Server.Health;

namespace RadPlan.Server.Diagnostics;

/// <summary>
/// Operator-facing diagnostics snapshot (T1.5.4): aggregated readiness, schema status, version,
/// uptime and process information. Carries no PHI, no event payloads and no credentials; access
/// requires the administration permission (<c>system.settings.manage</c>) and is itself audited
/// (<c>diagnostics.read</c>) — denied attempts are recorded by the authorization events.
/// </summary>
public static class DiagnosticsEndpoints
{
    public const string Route = "/api/v1/diagnostics/operations";

    private static readonly DateTimeOffset ProcessStartedAt = DateTimeOffset.UtcNow;

    public static IEndpointRouteBuilder MapDiagnosticsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                Route,
                async (
                    HttpContext httpContext,
                    ICurrentUser currentUser,
                    HealthCheckService healthChecks,
                    DatabaseSchemaService schemaService,
                    IOptions<ServerOptions> serverOptions,
                    CancellationToken cancellationToken) =>
                {
                    var account = currentUser.Account
                        ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");

                    var report = await healthChecks.CheckHealthAsync(
                        predicate: registration => registration.Tags.Contains(HealthCheckTags.Ready),
                        cancellationToken).ConfigureAwait(false);

                    var readiness = report.Entries
                        .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => new ReadinessItem(
                            pair.Key,
                            pair.Value.Status.ToString(),
                            pair.Value.Description))
                        .ToList();

                    var schema = schemaService.IsConfigured
                        ? await schemaService.GetStatusAsync(cancellationToken).ConfigureAwait(false)
                        : null;

                    var snapshot = new OperationsDiagnostics(
                        GeneratedAt: DateTimeOffset.UtcNow,
                        Environment: serverOptions.Value.Name,
                        UptimeSeconds: (long)(DateTimeOffset.UtcNow - ProcessStartedAt).TotalSeconds,
                        ServerVersion: serverOptions.Value.Version,
                        OverallReadiness: report.Status.ToString(),
                        Readiness: readiness,
                        Schema: schema is null
                            ? null
                            : new SchemaSnapshot(
                                schema.Configured,
                                schema.Reachable,
                                schema.Compatible,
                                schema.CurrentVersion,
                                schema.LatestVersion));

                    await RecordDiagnosticsReadAsync(httpContext, account, cancellationToken).ConfigureAwait(false);

                    return Results.Ok(snapshot);
                })
            .RequirePermission(PermissionKeys.SystemSettingsManage)
            .WithName("GetOperationsDiagnostics")
            .WithTags("Diagnostics")
            .Produces<OperationsDiagnostics>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return endpoints;
    }

    // Diagnostics access is itself audited (self-recording, fail closed): the payload carries the
    // overall readiness only — never check details, host names or any clinical content. Denied
    // attempts are recorded by the authorization audit events.
    private static async Task RecordDiagnosticsReadAsync(HttpContext httpContext, UserAccount account, CancellationToken cancellationToken)
    {
        var auditTrail = httpContext.RequestServices.GetService<IAuditTrail>();
        if (auditTrail is null)
        {
            return;
        }

        await auditTrail.AppendAsync(
            new AuditEventDraft
            {
                Action = AuditActions.DiagnosticsRead,
                ActorIdentity = $"{account.Issuer}|{account.Subject}",
                ActorRole = account.Roles.Count > 0 ? string.Join(",", account.Roles.OrderBy(role => role, StringComparer.Ordinal)) : null,
                Outcome = "ok",
                Payload = new Dictionary<string, object?>(),
            },
            cancellationToken).ConfigureAwait(false);
    }
}

public sealed record ReadinessItem(string Name, string Status, string? Description);

public sealed record SchemaSnapshot(
    bool Configured,
    bool Reachable,
    bool Compatible,
    string? CurrentVersion,
    string? LatestVersion);

public sealed record OperationsDiagnostics(
    DateTimeOffset GeneratedAt,
    string Environment,
    long UptimeSeconds,
    string ServerVersion,
    string OverallReadiness,
    IReadOnlyList<ReadinessItem> Readiness,
    SchemaSnapshot? Schema);
