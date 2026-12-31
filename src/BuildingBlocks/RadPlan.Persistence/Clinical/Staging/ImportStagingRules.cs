namespace RadPlan.Persistence.Clinical;

/// <summary>
/// Pure state-machine rules for the staged import pipeline (T2.2.4, architecture v0.3 §4).
/// Classification and rollup are computed here — never by callers and never by the database — so
/// the states (quarantined / conflicting / unresolved / complete / published) have one closed,
/// testable definition. The publishable set is exactly
/// <see cref="StagedObjectState.Complete"/>; every incomplete state is flagged and non-releasable.
/// </summary>
public static class ImportStagingRules
{
    /// <summary>Kinds of canonical targets a staged reference can resolve to.</summary>
    public enum ReferenceTarget
    {
        ImageSeries,
        StructureSet,
        Plan,
    }

    /// <summary>Required dependencies of one staged instance, derived from its modality.</summary>
    public enum ReferenceRequirement
    {
        /// <summary>Image-like instance: belongs to a series and must carry an explicit frame of reference.</summary>
        ImageWithFrameOfReference,

        /// <summary>RT structure set: must reference at least one resolvable image series.</summary>
        StructureSetReferencesSeries,

        /// <summary>RT plan: must reference at least one resolvable structure set.</summary>
        PlanReferencesStructureSet,

        /// <summary>RT dose: must reference at least one resolvable plan.</summary>
        DoseReferencesPlan,

        /// <summary>Registration: must reference at least one resolvable image series.</summary>
        RegistrationReferencesSeries,
    }

    /// <summary>Outcome of comparing an incoming instance with a previously observed SOP Instance UID.</summary>
    public enum UidComparison
    {
        /// <summary>First sighting of the UID.</summary>
        FirstSeen,

        /// <summary>Identical content hash under the same UID: a duplicate to absorb, never a second row.</summary>
        Duplicate,

        /// <summary>Different bytes under the same UID: a collision — flagged, never overwritten.</summary>
        Collision,
    }

    /// <summary>Compares an incoming instance against a previously observed SOP Instance UID.</summary>
    public static UidComparison CompareUid(string? existingChecksum, string incomingChecksum)
    {
        if (string.IsNullOrWhiteSpace(existingChecksum))
        {
            return UidComparison.FirstSeen;
        }

        return string.Equals(existingChecksum, incomingChecksum, StringComparison.Ordinal)
            ? UidComparison.Duplicate
            : UidComparison.Collision;
    }

    /// <summary>
    /// Derives the reference requirement from the DICOM modality. Unknown modalities are treated
    /// as image-like (fail closed: they still require an explicit frame of reference rather than
    /// being waved through as display-only data).
    /// </summary>
    public static ReferenceRequirement RequirementFor(string? modality) => modality?.Trim().ToUpperInvariant() switch
    {
        "RTSTRUCT" => ReferenceRequirement.StructureSetReferencesSeries,
        "RTPLAN" => ReferenceRequirement.PlanReferencesStructureSet,
        "RTDOSE" => ReferenceRequirement.DoseReferencesPlan,
        "REG" => ReferenceRequirement.RegistrationReferencesSeries,
        _ => ReferenceRequirement.ImageWithFrameOfReference,
    };

    /// <summary>Maps a modality to the canonical target kind its SOP Instance UID can satisfy.</summary>
    public static ReferenceTarget? TargetKindFor(string? modality) => modality?.Trim().ToUpperInvariant() switch
    {
        "RTSTRUCT" => ReferenceTarget.StructureSet,
        "RTPLAN" => ReferenceTarget.Plan,
        _ => null,
    };

    /// <summary>
    /// Evaluates the reference requirement against the explicit frame of reference and the
    /// resolvable-reference index (staged instances of the same batch plus already-canonical
    /// objects). Returns <see cref="StagedObjectState.Complete"/> only when every required
    /// dependency resolves; a partially resolved dependency set is
    /// <see cref="StagedObjectState.Partial"/> and a fully missing one
    /// <see cref="StagedObjectState.Unresolved"/> — both stay flagged and non-releasable
    /// (acceptance red line: incomplete references are never releasable). The resolution index
    /// doubles as a frame-of-reference index: an object whose own frame of reference is a known
    /// image-series frame resolves by frame compatibility instead of SOP-level references.
    /// </summary>
    /// <param name="resolvableTargets">Resolution key (SOP Instance UID or Frame of Reference UID) → target kind.</param>
    public static (StagedObjectState State, IReadOnlyList<StagedDiagnostic> Diagnostics) EvaluateReferences(
        ReferenceRequirement requirement,
        string? frameOfReferenceUid,
        IReadOnlyList<string> referencedSopInstanceUids,
        IReadOnlyDictionary<string, ReferenceTarget> resolvableTargets)
    {
        switch (requirement)
        {
            case ReferenceRequirement.ImageWithFrameOfReference:
                if (string.IsNullOrWhiteSpace(frameOfReferenceUid))
                {
                    return (StagedObjectState.Unresolved, [new StagedDiagnostic(
                        "import.unresolved_frame_of_reference",
                        "Image instance carries no Frame of Reference UID; the reference frame is never inferred (architecture §5.3).")]);
                }

                return (StagedObjectState.Complete, []);

            case ReferenceRequirement.StructureSetReferencesSeries:
            case ReferenceRequirement.RegistrationReferencesSeries:
                return EvaluateDependency(
                    frameOfReferenceUid,
                    referencedSopInstanceUids,
                    resolvableTargets,
                    ReferenceTarget.ImageSeries,
                    "import.unresolved_series_reference",
                    "Object carries no referenced SOP Instance UID; the image series it belongs to cannot be resolved.",
                    "Object resolves no image series; it stays flagged and non-releasable until the referenced instances are staged or the series frame of reference is known.",
                    "Some referenced SOP Instances did not resolve to an image series; stage the missing instances and re-resolve before publishing.");

            case ReferenceRequirement.PlanReferencesStructureSet:
                return EvaluateDependency(
                    frameOfReferenceUid,
                    referencedSopInstanceUids,
                    resolvableTargets,
                    ReferenceTarget.StructureSet,
                    "import.unresolved_structure_set_reference",
                    "Plan carries no referenced SOP Instance UID; the structure set it is defined on cannot be resolved.",
                    "Plan resolves no structure set; it stays flagged and non-releasable until the referenced structure set is staged or registered.",
                    "Some referenced SOP Instances did not resolve to a structure set; stage the missing structure set and re-resolve before publishing.");

            case ReferenceRequirement.DoseReferencesPlan:
                return EvaluateDependency(
                    frameOfReferenceUid,
                    referencedSopInstanceUids,
                    resolvableTargets,
                    ReferenceTarget.Plan,
                    "import.unresolved_plan_reference",
                    "Dose carries no referenced SOP Instance UID; the plan it was computed for cannot be resolved.",
                    "Dose resolves no plan; it stays flagged and non-releasable until the referenced plan is staged or registered.",
                    "Some referenced SOP Instances did not resolve to a plan; stage the missing plan and re-resolve before publishing.");

            default:
                return (StagedObjectState.Unresolved, [new StagedDiagnostic(
                    "import.unresolved_reference",
                    "Unknown reference requirement; the instance stays flagged and non-releasable.")]);
        }
    }

    private static (StagedObjectState, IReadOnlyList<StagedDiagnostic>) EvaluateDependency(
        string? frameOfReferenceUid,
        IReadOnlyList<string> referencedSopInstanceUids,
        IReadOnlyDictionary<string, ReferenceTarget> resolvableTargets,
        ReferenceTarget requiredTarget,
        string missingReferencesCode,
        string missingReferencesMessage,
        string nothingResolvesMessage,
        string partiallyResolvedMessage)
    {
        if (referencedSopInstanceUids.Count == 0)
        {
            // A frame-of-reference fallback is legitimate for series targets only: an object can
            // declare the frame it belongs to even when the individual image SOP UIDs are unknown.
            if (requiredTarget == ReferenceTarget.ImageSeries
                && !string.IsNullOrWhiteSpace(frameOfReferenceUid)
                && resolvableTargets.TryGetValue(frameOfReferenceUid, out var byFrame)
                && byFrame == ReferenceTarget.ImageSeries)
            {
                return (StagedObjectState.Complete, []);
            }

            return (StagedObjectState.Unresolved, [new StagedDiagnostic(missingReferencesCode, missingReferencesMessage)]);
        }

        var resolved = referencedSopInstanceUids
            .Where(uid => resolvableTargets.TryGetValue(uid, out var target) && target == requiredTarget)
            .ToList();

        if (resolved.Count == referencedSopInstanceUids.Count)
        {
            return (StagedObjectState.Complete, []);
        }

        if (resolved.Count > 0)
        {
            return (StagedObjectState.Partial, [new StagedDiagnostic("import.partial_references", partiallyResolvedMessage)]);
        }

        // Nothing resolved by SOP UID; the frame-of-reference fallback is still legitimate when the
        // object declares a frame that is a known image-series frame (same reference frame — never
        // merged, only matched exactly).
        if (requiredTarget == ReferenceTarget.ImageSeries
            && !string.IsNullOrWhiteSpace(frameOfReferenceUid)
            && resolvableTargets.TryGetValue(frameOfReferenceUid, out var frameTarget)
            && frameTarget == ReferenceTarget.ImageSeries)
        {
            return (StagedObjectState.Complete, []);
        }

        return (StagedObjectState.Unresolved, [new StagedDiagnostic(missingReferencesCode, nothingResolvesMessage)]);
    }

    /// <summary>True only for the publishable state. The red line: incomplete references stay flagged and non-releasable.</summary>
    public static bool IsPublishable(StagedObjectState state) => state == StagedObjectState.Complete;

    /// <summary>Rolls instance states up to the batch status.</summary>
    public static ImportBatchStatus Rollup(IReadOnlyCollection<StagedObjectState> states)
    {
        ArgumentNullException.ThrowIfNull(states);

        if (states.Count == 0 || states.All(state => state == StagedObjectState.Published))
        {
            return ImportBatchStatus.Published;
        }

        var pending = states.Where(state => state != StagedObjectState.Published).ToList();
        if (pending.All(state => state == StagedObjectState.Complete))
        {
            return ImportBatchStatus.Ready;
        }

        return pending.Any(state => state == StagedObjectState.Complete)
            ? ImportBatchStatus.Partial
            : ImportBatchStatus.Blocked;
    }
}
