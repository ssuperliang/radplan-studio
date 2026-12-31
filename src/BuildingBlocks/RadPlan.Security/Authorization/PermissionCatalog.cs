using RadPlan.Contracts.Security;

namespace RadPlan.Security.Authorization;

/// <summary>Definition of a known permission key used in diagnostics, validation and documentation.</summary>
public sealed record PermissionDefinition(string Key, string Category, string Description);

/// <summary>
/// Closed catalog of platform permissions. Unknown keys fail closed in authorization decisions
/// and are rejected at endpoint mapping time. Permissions are additive contract surface: keys are
/// never renamed or reused; clinical features add new keys here with their owning task.
/// </summary>
public static class PermissionCatalog
{
    private static readonly IReadOnlyList<PermissionDefinition> Definitions =
    [
        new(PermissionKeys.ArtifactRead, "clinical", "Download immutable clinical artifacts through short-lived access tokens."),
        new(PermissionKeys.PatientRead, "clinical", "View patient identity and worklist entries."),
        new(PermissionKeys.StructureRead, "clinical", "View contours and structure sets."),
        new(PermissionKeys.StructureEdit, "clinical", "Create and edit contours and structure sets."),
        new(PermissionKeys.PlanRead, "clinical", "View plans, prescriptions and plan revisions."),
        new(PermissionKeys.PlanEdit, "clinical", "Create and edit plans and prescriptions before approval."),
        new(PermissionKeys.PlanReview, "clinical", "Review plans and record review findings."),
        new(PermissionKeys.PlanApprove, "clinical", "Approve or reject plans for clinical use."),
        new(PermissionKeys.PlanImport, "clinical", "Stage, resolve, preview and publish DICOM imports into the clinical graph (F2.2 T2.2.4)."),
        new(PermissionKeys.DoseRead, "clinical", "View calculated dose results."),
        new(PermissionKeys.DoseCompute, "clinical", "Request and validate dose calculations."),
        new(PermissionKeys.MachineManage, "clinical", "Manage machine models and commissioning data."),
        new(PermissionKeys.UserManage, "administration", "Manage user activation, roles and scoped grants."),
        new(PermissionKeys.SystemSchemaRead, "administration", "Read database schema status and compatibility."),
        new(PermissionKeys.SystemSettingsManage, "administration", "Change site system settings."),
        new(PermissionKeys.AuditRead, "administration", "Read audit and security event records."),
    ];

    private static readonly IReadOnlyDictionary<string, PermissionDefinition> ByKey =
        Definitions.ToDictionary(definition => definition.Key, StringComparer.Ordinal);

    public static IReadOnlyList<PermissionDefinition> All => Definitions;

    public static bool TryGet(string? key, out PermissionDefinition definition)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            var candidate = key.Trim();
            if (ByKey.TryGetValue(candidate, out var found))
            {
                definition = found;
                return true;
            }
        }

        definition = null!;
        return false;
    }
}
