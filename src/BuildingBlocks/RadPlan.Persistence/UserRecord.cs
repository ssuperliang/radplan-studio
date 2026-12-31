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
}

/// <summary>Row in <c>platform.user_roles</c>.</summary>
public sealed class UserRoleRecord
{
    public Guid UserId { get; set; }

    public string Role { get; set; } = string.Empty;

    public UserRecord? User { get; set; }
}
