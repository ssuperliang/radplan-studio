using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using Microsoft.Extensions.Logging;

namespace RadPlan.Connectors.Dimse;

/// <summary>
/// C-STORE receiver (SCP) service. Accepts an association and hands each received SOP instance to
/// a process-wide handler so the connector can stage retrieved objects without persisting anything
/// itself. The handler is a static hook to keep this <see cref="DicomService"/> constructible by
/// fo-dicom's DI container with the fixed three-argument constructor contract.
/// </summary>
public sealed class CStoreReceiverService : DicomService, IDicomServiceProvider, IDicomCEchoProvider, IDicomCStoreProvider
{
    /// <summary>Process-wide handler invoked for each received C-STORE object. PHI-free by contract.</summary>
    internal static Func<DicomCStoreRequest, Task>? StoreHandler;

    public CStoreReceiverService(
        INetworkStream stream,
        Encoding fallbackEncoding,
        ILogger logger,
        DicomServiceDependencies dependencies)
        : base(stream, fallbackEncoding, logger, dependencies)
    {
    }

    public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
    {
        foreach (var context in association.PresentationContexts)
        {
            context.AcceptTransferSyntaxes(
                DicomTransferSyntax.ExplicitVRLittleEndian,
                DicomTransferSyntax.ImplicitVRLittleEndian);
        }

        return SendAssociationAcceptAsync(association);
    }

    public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();

    public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason)
    {
    }

    public void OnConnectionClosed(Exception exception)
    {
    }

    public Task<DicomCEchoResponse> OnCEchoRequestAsync(DicomCEchoRequest request)
        => Task.FromResult(new DicomCEchoResponse(request, DicomStatus.Success));

    public async Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
    {
        var handler = StoreHandler;
        if (handler is not null)
        {
            await handler(request).ConfigureAwait(false);
        }

        return new DicomCStoreResponse(request, DicomStatus.Success);
    }

    public Task OnCStoreRequestExceptionAsync(string tempFileName, Exception exception) => Task.CompletedTask;
}
