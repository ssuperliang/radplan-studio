namespace RadPlan.Persistence.Clinical;

/// <summary>
/// One structured, actionable diagnostic produced by a clinical service. Diagnostics are returned
/// with results (never as bare strings) so callers and the API layer can branch on the stable
/// <see cref="Code"/> while <see cref="Message"/> carries human-readable detail.
/// </summary>
public sealed record ClinicalDiagnostic(string Code, string Message)
{
    public override string ToString() => $"{Code}: {Message}";
}

/// <summary>
/// Identity of the actor performing a persistent clinical mutation. Clinical services fail
/// closed: every mutation requires an explicit actor, and there is no implicit "system" write
/// path. HTTP-layer authorization, audit-trail wiring and edit leases are layered on top of this
/// by the API surface (F2.1 T2.1.5/T2.1.6).
/// </summary>
public sealed record ClinicalActor
{
    public ClinicalActor(string identity, string? role = null, string? justification = null)
    {
        if (string.IsNullOrWhiteSpace(identity))
        {
            throw new ArgumentException(
                "An explicit actor identity is required for every persistent clinical mutation.",
                nameof(identity));
        }

        Identity = identity.Trim();
        Role = string.IsNullOrWhiteSpace(role) ? null : role.Trim();
        Justification = string.IsNullOrWhiteSpace(justification) ? null : justification.Trim();
    }

    /// <summary>Opaque actor identity (user id, service account, …); never empty.</summary>
    public string Identity { get; }

    /// <summary>Stable role key of the actor when known.</summary>
    public string? Role { get; }

    /// <summary>Caller-supplied justification for the mutation when applicable.</summary>
    public string? Justification { get; }
}
