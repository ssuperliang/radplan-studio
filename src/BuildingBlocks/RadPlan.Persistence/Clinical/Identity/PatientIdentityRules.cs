namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Pure decision rules for patient identity reconciliation (T2.1.1). This class is the
/// specification-based oracle for identity behaviour: it contains no I/O, is exercised by unit
/// tests that always run, and is applied by <see cref="PatientIdentityService"/> so the database
/// paths cannot drift from the specified rules.
/// </summary>
public static class PatientIdentityRules
{
    /// <summary>Decision for an <c>(issuer, identifier)</c> binding request against its current binding.</summary>
    public enum BindingDecision
    {
        /// <summary>No binding exists; the identifier may be attached to the requested patient.</summary>
        Attach,

        /// <summary>The identifier is already bound to the requested patient (idempotent).</summary>
        AlreadyBound,

        /// <summary>The identifier is bound to a different patient; attaching must create an explicit conflict, never re-bind or merge.</summary>
        Ambiguous,
    }

    /// <summary>Normalizes an issuer value: trimmed; null/whitespace becomes the unqualified issuer (empty string).</summary>
    public static string NormalizeIssuer(string? issuer) => string.IsNullOrWhiteSpace(issuer) ? string.Empty : issuer.Trim();

    /// <summary>Normalizes an identifier value and rejects empty identifiers with an actionable message.</summary>
    public static string NormalizeIdentifier(string identifier)
    {
        var normalized = identifier?.Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            throw new ArgumentException("A patient identifier must not be empty.", nameof(identifier));
        }

        return normalized;
    }

    public static BindingDecision DecideBinding(Guid? boundPatientId, Guid requestedPatientId) => boundPatientId switch
    {
        null => BindingDecision.Attach,
        var bound when bound.Value == requestedPatientId => BindingDecision.AlreadyBound,
        _ => BindingDecision.Ambiguous,
    };

    /// <summary>
    /// Identity lookup semantics: an open reconciliation conflict makes the identity ambiguous
    /// regardless of any existing binding (an explicit decision is required before clinical use);
    /// otherwise a bound identifier resolves to its patient and anything else is unmatched.
    /// </summary>
    public static IdentityLookupOutcome DecideLookup(bool hasIdentifierRow, bool hasOpenConflict)
    {
        if (hasOpenConflict)
        {
            return IdentityLookupOutcome.Ambiguous;
        }

        return hasIdentifierRow ? IdentityLookupOutcome.Matched : IdentityLookupOutcome.Unmatched;
    }

    /// <summary>Pure merge preconditions. Callers add existence/status checks that require I/O.</summary>
    public static IReadOnlyList<string> ValidateMerge(Guid sourcePatientId, Guid targetPatientId)
    {
        var problems = new List<string>();
        if (sourcePatientId == targetPatientId)
        {
            problems.Add($"Cannot merge patient {sourcePatientId} into itself; select two distinct patients.");
        }

        return problems;
    }

    /// <summary>
    /// Validates a conflict resolution decision. A merge requires a known incoming patient and a
    /// survivor selected among the two conflicting patients (never merging a patient into itself);
    /// non-merge resolutions must not silently select a survivor.
    /// </summary>
    public static IReadOnlyList<string> ValidateConflictResolution(
        IdentityConflictResolution resolution,
        Guid existingPatientId,
        Guid? incomingPatientId,
        Guid? targetPatientId)
    {
        var problems = new List<string>();

        switch (resolution)
        {
            case IdentityConflictResolution.Merge:
                if (incomingPatientId is null)
                {
                    problems.Add(
                        $"Conflict for existing patient {existingPatientId} has no incoming patient recorded; only a merge of two known patients can be resolved by merge.");
                }
                else if (targetPatientId is null)
                {
                    problems.Add("A merge resolution must explicitly select the surviving patient.");
                }
                else if (targetPatientId != existingPatientId && targetPatientId != incomingPatientId)
                {
                    problems.Add(
                        $"Merge survivor {targetPatientId} is neither the existing patient {existingPatientId} nor the incoming patient {incomingPatientId} of this conflict.");
                }

                break;

            case IdentityConflictResolution.KeepSeparate:
            case IdentityConflictResolution.ResolvedOther:
                if (targetPatientId is not null && targetPatientId != existingPatientId && targetPatientId != incomingPatientId)
                {
                    problems.Add(
                        $"Resolution survivor {targetPatientId} is neither the existing patient {existingPatientId} nor the incoming patient {incomingPatientId} of this conflict.");
                }

                break;

            default:
                problems.Add($"Unknown identity conflict resolution '{resolution}'.");
                break;
        }

        return problems;
    }

    /// <summary>
    /// Plausibility check for DICOM UID values (digits separated by dots, 64 characters maximum,
    /// no leading zeros per component). Structural plausibility only — registration semantics are
    /// an interoperability concern.
    /// </summary>
    public static bool IsPlausibleDicomUid(string? uid)
    {
        if (string.IsNullOrWhiteSpace(uid) || uid.Length > 64)
        {
            return false;
        }

        var components = uid.Split('.');
        if (components.Length < 2)
        {
            return false;
        }

        foreach (var component in components)
        {
            if (component.Length == 0 || component.Length > 1 && component[0] == '0')
            {
                return false;
            }

            foreach (var ch in component)
            {
                if (!char.IsAsciiDigit(ch))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Normalizes a course label and rejects empty labels with an actionable message.</summary>
    public static string NormalizeCourseLabel(string label)
    {
        var normalized = label?.Trim();
        if (string.IsNullOrEmpty(normalized))
        {
            throw new ArgumentException("A course label must not be empty.", nameof(label));
        }

        return normalized;
    }
}
