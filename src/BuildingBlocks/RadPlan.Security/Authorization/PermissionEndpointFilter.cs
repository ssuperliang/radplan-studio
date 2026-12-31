using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Errors;
using RadPlan.Security.Identity;

namespace RadPlan.Security.Authorization;

/// <summary>
/// Endpoint filter that blocks a handler unless the authenticated user is authorized for the
/// required permission (role grant or matching scoped grant). Denials return a RFC 9457 403
/// problem with <c>code: forbidden</c> and the required <c>permission</c> extension, matching the
/// capability gate convention. Unknown permission keys are rejected at construction time.
/// </summary>
public sealed class PermissionEndpointFilter : IEndpointFilter
{
    public const string ProblemType = "https://radplan.example/problems/permission-denied";

    private readonly string _permissionKey;

    public PermissionEndpointFilter(string permissionKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permissionKey);
        if (!PermissionCatalog.TryGet(permissionKey, out _))
        {
            throw new ArgumentException(
                $"Unknown permission key '{permissionKey}'. Add the key to {nameof(RadPlan.Contracts.Security.PermissionKeys)} and {nameof(PermissionCatalog)} first.",
                nameof(permissionKey));
        }

        _permissionKey = permissionKey;
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var httpContext = context.HttpContext;
        var currentUser = httpContext.RequestServices.GetRequiredService<ICurrentUser>();
        var account = currentUser.Account;
        if (account is null)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Unauthorized",
                detail: "Authentication is required. Supply a valid bearer token.",
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = RadPlanErrorCodes.Unauthorized,
                    ["traceId"] = Activity.Current?.Id ?? httpContext.TraceIdentifier,
                });
        }

        var authorization = httpContext.RequestServices.GetRequiredService<IClinicalAuthorization>();
        var decision = await authorization
            .AuthorizeAsync(account, _permissionKey, scope: null, httpContext.RequestAborted)
            .ConfigureAwait(false);
        if (decision.Allowed)
        {
            return await next(context);
        }

        return Results.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Permission denied",
            type: ProblemType,
            detail: $"Permission '{_permissionKey}' is required for this action.",
            extensions: new Dictionary<string, object?>
            {
                ["code"] = RadPlanErrorCodes.Forbidden,
                ["permission"] = _permissionKey,
                ["traceId"] = Activity.Current?.Id ?? httpContext.TraceIdentifier,
            });
    }
}
