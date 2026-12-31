using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace RadPlan.Security.Authorization;

/// <summary>Registers permission gates on minimal API endpoints.</summary>
public static class PermissionEndpointFilterExtensions
{
    /// <summary>
    /// Blocks the endpoint with a 403 <c>forbidden</c> problem unless the authenticated user has
    /// the required permission. Unknown keys are rejected at mapping time so a typo cannot
    /// silently leave an endpoint gated to a permission that never exists.
    /// </summary>
    public static RouteHandlerBuilder RequirePermission(this RouteHandlerBuilder builder, string permissionKey)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddEndpointFilter(new PermissionEndpointFilter(permissionKey));
        return builder;
    }
}
