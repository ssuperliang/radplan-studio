namespace RadPlan.Contracts.Security;

/// <summary>
/// Stable role keys for the four clinical/administrative separation-of-duties roles in
/// TPS-FR-163. Role keys are contract values: never rename or reuse one. Role-to-permission
/// mapping lives in <c>RolePermissionCatalog</c> (T1.3.4).
/// </summary>
public static class RadPlanRoleKeys
{
    public const string Planner = "planner";
    public const string Physicist = "physicist";
    public const string Physician = "physician";
    public const string Admin = "admin";

    public static IReadOnlyList<string> All { get; } = [Planner, Physicist, Physician, Admin];

    /// <summary>Normalizes a role claim value; unknown roles are ignored (fail closed).</summary>
    public static bool TryNormalize(string? value, out string role)
    {
        var candidate = value?.Trim().ToLowerInvariant();
        if (candidate is not null && All.Contains(candidate, StringComparer.Ordinal))
        {
            role = candidate;
            return true;
        }

        role = string.Empty;
        return false;
    }
}
