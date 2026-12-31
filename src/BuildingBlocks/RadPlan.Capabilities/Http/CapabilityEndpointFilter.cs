using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RadPlan.Contracts.Capabilities;
using RadPlan.Contracts.Errors;

namespace RadPlan.Capabilities.Http;

/// <summary>
/// Endpoint filter that blocks a handler when its required capability is not enabled for the
/// configured site. The 403 problem carries <c>code</c> = <c>capability_unavailable</c> plus the
/// <c>capability</c> key and every <c>blockers</c> entry, so callers get the same reasons the UI
/// read model exposes. Never throws for unknown keys: <see cref="ICapabilityRegistry"/> fails closed.
/// </summary>
public sealed class CapabilityEndpointFilter : IEndpointFilter
{
    public const string ProblemType = "https://radplan.example/problems/capability-unavailable";

    private readonly string _capabilityKey;

    public CapabilityEndpointFilter(string capabilityKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capabilityKey);
        _capabilityKey = capabilityKey;
    }

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var registry = context.HttpContext.RequestServices.GetRequiredService<ICapabilityRegistry>();
        var status = registry.Evaluate(_capabilityKey);

        if (status.Enabled)
        {
            return await next(context);
        }

        var detail = status.Blockers.Count > 0
            ? string.Join(" ", status.Blockers.Select(blocker => blocker.Message))
            : $"Capability '{status.Key}' is not enabled for this site.";

        return Results.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Capability unavailable",
            type: ProblemType,
            detail: detail,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = RadPlanErrorCodes.CapabilityUnavailable,
                ["capability"] = status.Key,
                ["blockers"] = status.Blockers,
                // The API contract requires traceId on every problem response; provide it here so
                // the gate stays contract-complete even in hosts without the server convention.
                ["traceId"] = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier,
            });
    }
}
