using RadPlan.Contracts.Security;
using RadPlan.Security.Authorization;
using RadPlan.Security.Identity;
using Xunit;

namespace RadPlan.Security.Tests;

public sealed class RolePermissionCatalogTests
{
    [Fact]
    public void Permission_catalog_matches_contract_keys_and_has_unique_non_empty_definitions()
    {
        var catalogKeys = PermissionCatalog.All.Select(item => item.Key).ToArray();

        Assert.Equal(PermissionKeys.All.OrderBy(key => key, StringComparer.Ordinal), catalogKeys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal(catalogKeys.Length, catalogKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(PermissionCatalog.All, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Category));
            Assert.False(string.IsNullOrWhiteSpace(item.Description));
            Assert.True(PermissionCatalog.TryGet(item.Key, out _));
        });
        Assert.False(PermissionCatalog.TryGet("made.up.permission", out _));
        Assert.False(PermissionCatalog.TryGet("", out _));
    }

    [Fact]
    public void Every_role_grant_is_a_known_permission_and_unknown_roles_get_nothing()
    {
        foreach (var role in RadPlanRoleKeys.All)
        {
            var permissions = RolePermissionCatalog.PermissionsForRole(role);
            Assert.NotEmpty(permissions);
            Assert.All(permissions, permission => Assert.True(PermissionCatalog.TryGet(permission, out _)));
        }

        Assert.Empty(RolePermissionCatalog.PermissionsForRole("superuser"));
        Assert.Empty(RolePermissionCatalog.PermissionsForRoles(["unknown", "SUPERUSER"]));
        Assert.False(RolePermissionCatalog.RolesGrant(["planner"], "made.up.permission"));
        Assert.False(RolePermissionCatalog.RolesGrant(null, PermissionKeys.PlanEdit));
    }

    [Fact]
    public void Role_permissions_follow_least_privilege_and_separation_of_duties()
    {
        static bool Has(string role, string permission) =>
            RolePermissionCatalog.PermissionsForRole(role).Contains(permission, StringComparer.Ordinal);

        // Authoring and approval are mutually exclusive (and belong to different roles).
        Assert.False(Has(RadPlanRoleKeys.Planner, PermissionKeys.PlanApprove));
        Assert.False(Has(RadPlanRoleKeys.Physician, PermissionKeys.PlanEdit));
        var editAndApprove = RolePermissionCatalog.PermissionsForRole(RadPlanRoleKeys.Planner)
            .Intersect(RolePermissionCatalog.PermissionsForRole(RadPlanRoleKeys.Physician), StringComparer.Ordinal)
            .ToArray();
        Assert.DoesNotContain(PermissionKeys.PlanApprove, editAndApprove);
        Assert.DoesNotContain(PermissionKeys.PlanEdit, editAndApprove);

        // Specialized clinical actions stay with their role.
        Assert.True(Has(RadPlanRoleKeys.Planner, PermissionKeys.StructureEdit));
        Assert.False(Has(RadPlanRoleKeys.Physicist, PermissionKeys.StructureEdit));
        Assert.False(Has(RadPlanRoleKeys.Physician, PermissionKeys.StructureEdit));
        Assert.True(Has(RadPlanRoleKeys.Physicist, PermissionKeys.DoseCompute));
        Assert.False(Has(RadPlanRoleKeys.Planner, PermissionKeys.DoseCompute));
        Assert.False(Has(RadPlanRoleKeys.Physician, PermissionKeys.DoseCompute));

        // Administration never holds clinical permissions, and clinical roles never hold admin permissions.
        var adminPermissions = RolePermissionCatalog.PermissionsForRole(RadPlanRoleKeys.Admin);
        Assert.Contains(PermissionKeys.UserManage, adminPermissions);
        Assert.Contains(PermissionKeys.SystemSchemaRead, adminPermissions);
        Assert.DoesNotContain(adminPermissions, permission => permission is PermissionKeys.PlanEdit
            or PermissionKeys.PlanApprove
            or PermissionKeys.StructureEdit
            or PermissionKeys.DoseCompute
            or PermissionKeys.PatientRead
            or PermissionKeys.ArtifactRead);
        foreach (var clinicalRole in new[] { RadPlanRoleKeys.Planner, RadPlanRoleKeys.Physicist, RadPlanRoleKeys.Physician })
        {
            var permissions = RolePermissionCatalog.PermissionsForRole(clinicalRole);
            Assert.DoesNotContain(PermissionKeys.UserManage, permissions);
            Assert.DoesNotContain(PermissionKeys.SystemSchemaRead, permissions);
            Assert.DoesNotContain(PermissionKeys.SystemSettingsManage, permissions);
            Assert.DoesNotContain(PermissionKeys.AuditRead, permissions);
            Assert.Contains(PermissionKeys.ArtifactRead, permissions);
        }
    }

    [Fact]
    public void Multiple_roles_union_permissions_when_sorted_and_distinct()
    {
        var permissions = RolePermissionCatalog.PermissionsForRoles([RadPlanRoleKeys.Physicist, RadPlanRoleKeys.Planner, "unknown"]);

        Assert.Equal(permissions.OrderBy(item => item, StringComparer.Ordinal).ToArray(), permissions.ToArray());
        Assert.Equal(permissions.Distinct(StringComparer.Ordinal).Count(), permissions.Count);
        Assert.Contains(PermissionKeys.PlanEdit, permissions);
        Assert.Contains(PermissionKeys.DoseCompute, permissions);
        Assert.DoesNotContain(PermissionKeys.UserManage, permissions);
    }

    [Fact]
    public void Unknown_permission_key_is_rejected_when_mapping_a_permission_gate()
    {
        var exception = Assert.Throws<ArgumentException>(() => new PermissionEndpointFilter("made.up.permission"));
        Assert.Contains("Unknown permission key", exception.Message, StringComparison.Ordinal);

        var filter = new PermissionEndpointFilter(PermissionKeys.SystemSchemaRead);
        Assert.NotNull(filter);
    }
}
