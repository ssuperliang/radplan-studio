using RadPlan.Contracts.Security;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;
using RadPlan.Server.Telemetry;

namespace RadPlan.Server.Security;

/// <summary>Returns the authenticated user's provisioned identity, roles, token expiry and effective permissions.</summary>
public static class SessionEndpoint
{
    public const string Route = "/api/v1/session";

    public static IEndpointRouteBuilder MapSessionEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
                Route,
                (ICurrentUser currentUser, TimeProvider timeProvider) =>
                    RadPlanTelemetry.Track("session_read", () =>
                    {
                        var account = currentUser.Account
                            ?? throw new InvalidOperationException("Authenticated request has no provisioned user account.");
                        var expiresAt = currentUser.ExpiresAt ?? timeProvider.GetUtcNow();
                        return Results.Ok(new SessionInfo(
                            account.UserId.ToString("D"),
                            account.Issuer,
                            account.Subject,
                            account.DisplayName,
                            account.Roles,
                            expiresAt,
                            RolePermissionCatalog.PermissionsForRoles(account.Roles)));
                    }))
            .RequireAuthorization()
            .WithName("GetSession")
            .WithTags("Security")
            .Produces<SessionInfo>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return endpoints;
    }
}
