using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using RadPlan.Contracts.Errors;

namespace RadPlan.Server.ProblemDetails;

/// <summary>
/// Shared customization for every RFC 9457 problem response: a stable machine-readable
/// <c>code</c> plus the <c>traceId</c> that links the response to server logs and the audit trail.
/// The API contract (<see cref="ProblemDocument"/> / radplan-api-v1.json) declares both members
/// required, so this convention guarantees them for framework-generated 404s, unhandled
/// exceptions and any endpoint that defers to the problem details service. Extensions already
/// provided by an endpoint (for example the capability gate) are kept untouched.
/// </summary>
public static class RadPlanProblemDetailsConvention
{
    public static void Customize(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!context.ProblemDetails.Extensions.ContainsKey("traceId"))
        {
            var traceId = Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
            if (!string.IsNullOrEmpty(traceId))
            {
                context.ProblemDetails.Extensions["traceId"] = traceId;
            }
        }

        if (!context.ProblemDetails.Extensions.ContainsKey("code"))
        {
            var status = context.ProblemDetails.Status ?? context.HttpContext.Response.StatusCode;
            context.ProblemDetails.Extensions["code"] = RadPlanErrorCodes.ForStatusCode(status);
        }
    }
}
