namespace RadPlan.Contracts.Security;

/// <summary>
/// Stable permission keys evaluated by the server and returned in <c>SessionInfo.permissions</c>.
/// Clients check the server-issued permission list instead of duplicating role rules. Permission
/// keys are contract values: never rename or reuse one. The role→permission mapping lives in
/// <c>RolePermissionCatalog</c> (T1.3.4).
/// </summary>
public static class PermissionKeys
{
    public const string ArtifactRead = "artifact.read";

    public const string PatientRead = "patient.read";

    public const string StructureRead = "structure.read";
    public const string StructureEdit = "structure.edit";

    public const string PlanRead = "plan.read";
    public const string PlanEdit = "plan.edit";
    public const string PlanReview = "plan.review";
    public const string PlanApprove = "plan.approve";
    public const string PlanImport = "plan.import";

    public const string DoseRead = "dose.read";
    public const string DoseCompute = "dose.compute";

    public const string MachineManage = "machine.manage";

    public const string UserManage = "user.manage";
    public const string SystemSchemaRead = "system.schema.read";
    public const string SystemSettingsManage = "system.settings.manage";
    public const string AuditRead = "audit.read";

    public static IReadOnlyList<string> All { get; } =
    [
        ArtifactRead,
        PatientRead,
        StructureRead,
        StructureEdit,
        PlanRead,
        PlanEdit,
        PlanReview,
        PlanApprove,
        PlanImport,
        DoseRead,
        DoseCompute,
        MachineManage,
        UserManage,
        SystemSchemaRead,
        SystemSettingsManage,
        AuditRead,
    ];
}

/// <summary>Stable scope-type values for scoped grants in <c>platform.user_scopes</c>.</summary>
public static class AuthorizationScopeTypes
{
    public const string Site = "site";
    public const string Patient = "patient";
    public const string Course = "course";

    public static IReadOnlyList<string> All { get; } = [Site, Patient, Course];

    /// <summary>Normalizes a scope-type value; unknown values are rejected (fail closed).</summary>
    public static bool TryNormalize(string? value, out string scopeType)
    {
        var candidate = value?.Trim().ToLowerInvariant();
        if (candidate is not null && All.Contains(candidate, StringComparer.Ordinal))
        {
            scopeType = candidate;
            return true;
        }

        scopeType = string.Empty;
        return false;
    }
}

/// <summary>
/// Optional resource scope for an authorization decision. An empty scope addresses a platform-wide
/// action; populated dimensions identify the site, patient and/or course being accessed.
/// </summary>
public sealed record AuthorizationScope(string? SiteId = null, string? PatientId = null, string? CourseId = null)
{
    public static AuthorizationScope Empty { get; } = new();

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(SiteId)
        && string.IsNullOrWhiteSpace(PatientId)
        && string.IsNullOrWhiteSpace(CourseId);
}
