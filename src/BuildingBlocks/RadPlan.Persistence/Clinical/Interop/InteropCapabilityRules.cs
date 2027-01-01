namespace RadPlan.Persistence.Clinical;

using RadPlan.Contracts.Errors;

/// <summary>
/// Pre-transfer capability rules (T2.3.3, TPS-FR-144 acceptance: reject unsupported features
/// before transfer). Pure functions over the profile record; the service layer turns refusals
/// into <see cref="ClinicalConflictException"/> with stable problem codes, so callers branch on
/// codes, never message content.
/// </summary>
public static class InteropCapabilityRules
{
    /// <summary>Stable machine-readable refusal codes (PHI-free); sourced from the contract registry.</summary>
    public const string OperationUnsupported = RadPlanErrorCodes.CapabilityOperationRefused;
    public const string SopClassUnsupported = RadPlanErrorCodes.InteropSopClassUnsupported;
    public const string TransferSyntaxUnsupported = RadPlanErrorCodes.InteropTransferSyntaxUnsupported;

    /// <summary>
    /// Pre-flight check: is the operation (with optional SOP class / transfer syntax constraints)
    /// declared by the profile? Returns the refusal code + message when blocked.
    /// </summary>
    public static (bool Allowed, string? Code, string? Message) Check(
        ConnectorCapabilityProfileRecord profile,
        InteropCapabilityOperation operation,
        string? sopClassUid = null,
        string? transferSyntaxUid = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var operationSupported = operation switch
        {
            InteropCapabilityOperation.Discover => profile.SupportsRetrieve,
            InteropCapabilityOperation.Query => profile.SupportsQuery,
            InteropCapabilityOperation.Retrieve => profile.SupportsRetrieve,
            InteropCapabilityOperation.Store => profile.SupportsStore,
            InteropCapabilityOperation.Push => profile.SupportsPush,
            _ => false,
        };

        if (!operationSupported)
        {
            return (false, OperationUnsupported,
                $"Source {profile.SourceLabel} ({profile.SourceKind}) does not declare support for {operation} transfers.");
        }

        if (!string.IsNullOrWhiteSpace(sopClassUid)
            && profile.SupportedSopClasses.Count > 0
            && !profile.SupportedSopClasses.Contains(sopClassUid, StringComparer.Ordinal))
        {
            return (false, SopClassUnsupported,
                $"Source {profile.SourceLabel} does not declare SOP class {sopClassUid}.");
        }

        if (!string.IsNullOrWhiteSpace(transferSyntaxUid)
            && profile.SupportedTransferSyntaxes.Count > 0
            && !profile.SupportedTransferSyntaxes.Contains(transferSyntaxUid, StringComparer.Ordinal))
        {
            return (false, TransferSyntaxUnsupported,
                $"Source {profile.SourceLabel} does not declare transfer syntax {transferSyntaxUid}.");
        }

        return (true, null, null);
    }
}
