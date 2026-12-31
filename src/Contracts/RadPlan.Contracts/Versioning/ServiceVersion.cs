namespace RadPlan.Contracts.Versioning;

/// <summary>
/// Public version and compatibility declaration for the running application server (contract v1).
/// Clients compare their installed version with <see cref="MinimumClientVersion"/> and the server
/// build with <see cref="MinimumServerVersion"/> before opening a workspace, so incompatible
/// deployments fail closed with an actionable upgrade/rollback message (TPS-FR-165, AR-009).
/// </summary>
public sealed record ServiceVersion(
    string Product,
    string ServerVersion,
    string ApiVersion,
    string MinimumClientVersion,
    string MinimumServerVersion);
