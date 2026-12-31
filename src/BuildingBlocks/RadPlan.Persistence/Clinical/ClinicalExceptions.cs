namespace RadPlan.Persistence.Clinical;

/// <summary>
/// A referenced clinical entity (revision, object, patient, study, …) does not exist. Thrown
/// instead of a bare <see cref="InvalidOperationException"/> so the API layer can map it to a
/// stable <c>404 not_found</c> problem by type instead of string-matching messages (F2.1 review
/// fix F3). Actionable message included; safe to surface to clients.
/// </summary>
public sealed class ClinicalNotFoundException(string message) : InvalidOperationException(message);

/// <summary>
/// A clinical rule refuses the requested operation (illegal transition, compatibility guard,
/// identity guard, idempotency fingerprint mismatch, …). Carries the stable problem
/// <see cref="ProblemCode"/> (a <see cref="RadPlan.Contracts.Errors.RadPlanErrorCodes"/> member)
/// so the API layer maps it to a <c>409 conflict</c> problem with the right machine-readable code
/// by type instead of string-matching messages (F2.1 review fix F3).
/// </summary>
public sealed class ClinicalConflictException : InvalidOperationException
{
    /// <summary>Stable machine-readable problem code for the 409 response (<c>code</c> member).</summary>
    public string ProblemCode { get; }

    /// <summary>Conflict with an actionable message but no inner exception.</summary>
    public ClinicalConflictException(string problemCode, string message)
        : base(message) => ProblemCode = problemCode;

    /// <summary>Conflict with a preserved inner exception (e.g. a caught <see cref="DbUpdateException"/> race).</summary>
    public ClinicalConflictException(string problemCode, string message, Exception innerException)
        : base(message, innerException) => ProblemCode = problemCode;
}
