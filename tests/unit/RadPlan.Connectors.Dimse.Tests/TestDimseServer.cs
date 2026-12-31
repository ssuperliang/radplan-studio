using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using Microsoft.Extensions.Logging;

namespace RadPlan.Connectors.Dimse.Tests;

/// <summary>
/// In-process DIMSE SCP used as the test oracle for the connector's SCU operations. Serves C-ECHO
/// (via association accept), C-FIND (study level), C-GET (instance level) and C-STORE. Fixture data
/// is process-static and reset per test; it contains no PHI (synthetic UIDs only).
/// </summary>
public sealed class TestDimseServer : DicomService, IDicomServiceProvider, IDicomCEchoProvider, IDicomCFindProvider, IDicomCGetProvider, IDicomCStoreProvider
{
    internal static readonly List<DicomDataset> FindResults = [];
    internal static readonly List<DicomDataset> StoredObjects = [];

    public TestDimseServer(INetworkStream stream, Encoding fallbackEncoding, ILogger logger, DicomServiceDependencies dependencies)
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

    public async IAsyncEnumerable<DicomCFindResponse> OnCFindRequestAsync(DicomCFindRequest request)
    {
        foreach (var dataset in FindResults.ToArray())
        {
            yield return new DicomCFindResponse(request, DicomStatus.Pending) { Dataset = dataset };
        }

        yield return new DicomCFindResponse(request, DicomStatus.Success);
    }

    public async IAsyncEnumerable<DicomCGetResponse> OnCGetRequestAsync(DicomCGetRequest request)
    {
        foreach (var dataset in FindResults.ToArray())
        {
            yield return new DicomCGetResponse(request, DicomStatus.Pending) { Dataset = dataset };
        }

        yield return new DicomCGetResponse(request, DicomStatus.Success);
    }

    public Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
    {
        if (request.File is not null)
        {
            StoredObjects.Add(request.File.Dataset);
        }

        return Task.FromResult(new DicomCStoreResponse(request, DicomStatus.Success));
    }

    public Task OnCStoreRequestExceptionAsync(string tempFileName, Exception exception) => Task.CompletedTask;
}
