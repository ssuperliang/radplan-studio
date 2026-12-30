using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using RadPlan.Contracts.Capabilities;

namespace RadPlan.Capabilities.Http;

/// <summary>Registers capability gates on minimal API endpoints.</summary>
public static class CapabilityEndpointFilterExtensions
{
    /// <summary>
    /// Blocks the endpoint with a 403 <c>capability_unavailable</c> problem unless the capability
    /// is enabled for the site. Unknown keys are rejected at startup (mapping time) so a typo
    /// cannot silently leave an endpoint gated to a capability that never exists.
    /// </summary>
    public static RouteHandlerBuilder RequireCapability(this RouteHandlerBuilder builder, string capabilityKey)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (!CapabilityCatalog.TryGet(capabilityKey, out _))
        {
            throw new ArgumentException(
                $"Unknown capability key '{capabilityKey}'. Use a key from {nameof(CapabilityKeys)} and add the definition to {nameof(CapabilityCatalog)}.",
                nameof(capabilityKey));
        }

        builder.AddEndpointFilter(new CapabilityEndpointFilter(capabilityKey));
        return builder;
    }
}
