using RadPlan.Audit;
using RadPlan.Contracts.Audit;
using RadPlan.Contracts.Pagination;
using RadPlan.Contracts.Security;
using RadPlan.Persistence;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;

namespace RadPlan.Server.Audit;

/// <summary>
/// Permissioned audit-trail read endpoints (T1.5.3). Both endpoints require
/// <c>audit.read</c> and record the access itself as an audit event — reads never expose queried
/// content in the event payload. Fail closed: a missing/incompatible audit schema surfaces as a
/// problem response, not as an empty trail.
/// </summary>
public static class AuditEndpoints
{
    public const string EventsRoute = "/api/v1/audit/events";
    public const string VerifyRoute = "/api/v1/audit/verify";

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                EventsRoute,
                async (
                    ICurrentUser currentUser,
                    IAuditTrail auditTrail,
                    int? limit,
                    string? cursor,
                    CancellationToken cancellationToken) =>
                {
                    var account = RequireAccount(currentUser);
                    var page = PageRequest.Create(limit, cursor);
                    var result = await auditTrail.ListAsync(page, cancellationToken).ConfigureAwait(false);
                    await AppendReadEventAsync(
                        auditTrail,
                        account,
                        AuditActions.AuditRead,
                        new Dictionary<string, object?>
                        {
                            ["limit"] = page.Limit,
                            ["returned"] = result.Items.Count,
                            ["has_more"] = result.HasMore,
                        },
                        cancellationToken).ConfigureAwait(false);
                    return Results.Ok(result);
                })
            .RequirePermission(PermissionKeys.AuditRead)
            .WithName("ListAuditEvents")
            .WithTags("Audit")
            .Produces<PageResponse<AuditEvent>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(
                VerifyRoute,
                async (
                    ICurrentUser currentUser,
                    IAuditTrail auditTrail,
                    CancellationToken cancellationToken) =>
                {
                    var account = RequireAccount(currentUser);
                    var report = await auditTrail.VerifyAsync(cancellationToken).ConfigureAwait(false);
                    await AppendReadEventAsync(
                        auditTrail,
                        account,
                        AuditActions.AuditVerify,
                        new Dictionary<string, object?>
                        {
                            ["verified"] = report.Verified,
                            ["event_count"] = report.EventCount,
                        },
                        cancellationToken).ConfigureAwait(false);
                    return Results.Ok(report);
                })
            .RequirePermission(PermissionKeys.AuditRead)
            .WithName("VerifyAuditTrail")
            .WithTags("Audit")
            .Produces<AuditVerificationReport>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static UserAccount RequireAccount(ICurrentUser currentUser) =>
        currentUser.Account
            ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");

    // Audit reads are themselves audited (self-recording); the payload carries pagination shape
    // only — never event content. An audit failure of the self-record aborts the read (fail
    // closed) so an unrecorded read can never return trail data.
    private static async Task AppendReadEventAsync(
        IAuditTrail auditTrail,
        UserAccount account,
        string action,
        Dictionary<string, object?> payload,
        CancellationToken cancellationToken)
    {
        await auditTrail.AppendAsync(
            new AuditEventDraft
            {
                Action = action,
                ActorIdentity = $"{account.Issuer}|{account.Subject}",
                ActorRole = account.Roles.Count > 0 ? string.Join(",", account.Roles.OrderBy(role => role, StringComparer.Ordinal)) : null,
                Outcome = "ok",
                Payload = payload,
            },
            cancellationToken).ConfigureAwait(false);
    }
}
