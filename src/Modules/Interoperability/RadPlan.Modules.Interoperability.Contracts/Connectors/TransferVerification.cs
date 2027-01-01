namespace RadPlan.Modules.Interoperability.Contracts.Connectors;

/// <summary>
/// Identity of one object a transfer pushed, as observed server-side from the verified bytes
/// (never a caller claim). Reconciliation needs these keys to ask the destination whether the
/// objects are actually there; the journal stores them next to the checksummed payload refs
/// (PHI-free: UIDs only).
/// </summary>
public sealed record TransferObjectKey(
    string SourceId,
    string StudyInstanceUid,
    string SeriesInstanceUid,
    string SopInstanceUid);

/// <summary>Request to verify which of the recorded objects the destination currently holds.</summary>
public sealed record TransferVerificationRequest(IReadOnlyList<TransferObjectKey> Objects);

/// <summary>
/// Result of a destination verification (SDK 1.1 optional capability). <see cref="PresentSourceIds"/>
/// and <see cref="AbsentSourceIds"/> are source ids from the request: anything not proven present
/// is treated as absent by reconciliation (fail-closed — absence of evidence is not delivery).
/// </summary>
public sealed record TransferVerificationResult(
    string VerificationId,
    IReadOnlyList<string> PresentSourceIds,
    IReadOnlyList<string> AbsentSourceIds,
    IReadOnlyList<SourceDiagnostic> Diagnostics);

/// <summary>
/// Optional capability interface (connector SDK 1.1, additive to the seven-method
/// <see cref="ISourceConnector"/> port): ask the destination which of the recorded objects it
/// currently holds, so reconciliation can derive a fresh receipt from the destination's observed
/// state instead of trusting an operator-typed claim. Adapters that cannot query their
/// destination simply do not implement it; callers fail closed.
/// </summary>
public interface ITransferVerificationConnector
{
    /// <summary>
    /// Checks each object against the destination. Throws typed
    /// <see cref="ConnectorException"/>s when the destination cannot be queried (timeout,
    /// authentication, transient exhaustion); returns per-object presence otherwise.
    /// </summary>
    Task<TransferVerificationResult> VerifyTransferAsync(TransferVerificationRequest request, CancellationToken cancellationToken = default);
}
