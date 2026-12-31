namespace RadPlan.Persistence;

/// <summary>Row in <c>platform.users</c>: local account provisioned from a validated external identity.</summary>
public sealed class UserRecord
{
    public Guid UserId { get; set; }

    public string Issuer { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    public ICollection<UserRoleRecord> Roles { get; set; } = new List<UserRoleRecord>();

    public ICollection<UserScopeRecord> Scopes { get; set; } = new List<UserScopeRecord>();
}

/// <summary>Row in <c>platform.user_roles</c>.</summary>
public sealed class UserRoleRecord
{
    public Guid UserId { get; set; }

    public string Role { get; set; } = string.Empty;

    public UserRecord? User { get; set; }
}

/// <summary>
/// Row in <c>platform.user_scopes</c>: an additive permission grant limited to one site, patient
/// or course. Global permissions come from the role catalog; scoped grants only add access for
/// the matching scope.
/// </summary>
public sealed class UserScopeRecord
{
    public Guid UserId { get; set; }

    /// <summary>Scope type: <c>site</c>, <c>patient</c> or <c>course</c>.</summary>
    public string ScopeType { get; set; } = string.Empty;

    /// <summary>Opaque identifier of the site, patient or course.</summary>
    public string ScopeId { get; set; } = string.Empty;

    /// <summary>Permission key from <c>PermissionKeys</c>.</summary>
    public string Permission { get; set; } = string.Empty;

    public DateTimeOffset GrantedAt { get; set; }

    public UserRecord? User { get; set; }
}
