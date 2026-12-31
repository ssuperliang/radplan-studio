using FellowOakDicom.Network;
using RadPlan.Connectors.DicomCommon;

namespace RadPlan.Connectors.Dimse;

/// <summary>
/// Starts the in-process C-STORE receiver (SCP) so the connector can receive objects pushed to it
/// (for example as a C-MOVE destination or a direct push). The receiver owns no storage; received
/// objects are handed to the caller-supplied handler. PHI-free by contract.
/// </summary>
public static class DimseStoreReceiver
{
    /// <summary>Starts the receiver on <paramref name="port"/> and installs <paramref name="handler"/>.</summary>
    public static IDicomServer Start(int port, Func<DicomCStoreRequest, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        DicomConnectorBootstrap.EnsureInitialized();
        CStoreReceiverService.StoreHandler = handler;
        return DicomServerFactory.Create<CStoreReceiverService>(port);
    }
}
