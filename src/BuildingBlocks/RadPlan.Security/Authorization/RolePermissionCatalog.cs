using RadPlan.Contracts.Security;

namespace RadPlan.Security.Authorization;

/// <summary>
/// Least-privilege role→permission mapping for the four separation-of-duties roles
/// (TPS-FR-163). Role permissions are the global baseline; scoped grants in
/// <c>platform.user_scopes</c> add permissions for specific sites, patients or courses only.
/// Unknown roles contribute no permissions (fail closed). Invariants:
/// <list type="bullet">
/// <item>Clinical authoring (plan.edit) and clinical approval (plan.approve) are mutually exclusive.</item>
/// <item>Administration permissions are never granted to clinical roles and clinical permissions are never granted to admin.</item>
/// <item>Dose computation belongs to the physicist role; structure editing to the planner role.</item>
/// <item>Artifact download is granted to the three clinical roles; admin has no clinical artifact access.</item>
/// </list>
/// </summary>
public static class RolePermissionCatalog
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> ByRole =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [RadPlanRoleKeys.Planner] =
            [
                PermissionKeys.ArtifactRead,
                PermissionKeys.PatientRead,
                PermissionKeys.StructureRead,
                PermissionKeys.StructureEdit,
                PermissionKeys.PlanRead,
                PermissionKeys.PlanEdit,
                PermissionKeys.PlanImport,
            ],
            [RadPlanRoleKeys.Physicist] =
            [
                PermissionKeys.ArtifactRead,
                PermissionKeys.PatientRead,
                PermissionKeys.StructureRead,
                PermissionKeys.PlanRead,
                PermissionKeys.PlanImport,
                PermissionKeys.DoseRead,
                PermissionKeys.DoseCompute,
                PermissionKeys.MachineManage,
            ],
            [RadPlanRoleKeys.Physician] =
            [
                PermissionKeys.ArtifactRead,
                PermissionKeys.PatientRead,
                PermissionKeys.StructureRead,
                PermissionKeys.PlanRead,
                PermissionKeys.PlanReview,
                PermissionKeys.PlanApprove,
            ],
            [RadPlanRoleKeys.Admin] =
            [
                PermissionKeys.UserManage,
                PermissionKeys.SystemSchemaRead,
                PermissionKeys.SystemSettingsManage,
                PermissionKeys.AuditRead,
            ],
        };

    /// <summary>Permissions granted to a single role; unknown roles return an empty list.</summary>
    public static IReadOnlyList<string> PermissionsForRole(string? role)
    {
        var normalized = role?.Trim().ToLowerInvariant();
        return normalized is not null && ByRole.TryGetValue(normalized, out var permissions)
            ? permissions
            : [];
    }

    /// <summary>Sorted, distinct global permissions granted by a set of role keys; unknown roles are ignored.</summary>
    public static IReadOnlyList<string> PermissionsForRoles(IEnumerable<string>? roles)
    {
        if (roles is null)
        {
            return [];
        }

        return roles
            .SelectMany(PermissionsForRole)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>True when any of the user's roles grants the permission globally.</summary>
    public static bool RolesGrant(IEnumerable<string>? roles, string permission)
    {
        if (roles is null || string.IsNullOrWhiteSpace(permission))
        {
            return false;
        }

        return roles.Any(role => PermissionsForRole(role).Contains(permission, StringComparer.Ordinal));
    }
}
