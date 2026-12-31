using System.Net;
using System.Net.Sockets;
using FellowOakDicom;
using FellowOakDicom.Network;
using RadPlan.Connectors.DicomCommon;
using Xunit.Sdk;

namespace RadPlan.Connectors.Dimse.Tests;

/// <summary>
/// Starts the in-process DIMSE SCP on an ephemeral free port and disposes it. If the environment
/// cannot bind a socket (CI without networking), tests skip instead of failing.
/// </summary>
public sealed class DimseTestEnvironment : IDisposable
{
    private IDicomServer? _server;

    public int Port { get; }

    private DimseTestEnvironment(int port, IDicomServer server)
    {
        Port = port;
        _server = server;
    }

    public static DimseTestEnvironment Start()
    {
        DicomConnectorBootstrap.EnsureInitialized();
        var port = GetFreePort();
        try
        {
            var server = DicomServerFactory.Create<TestDimseServer>(port);
            return new DimseTestEnvironment(port, server);
        }
        catch (Exception ex) when (ex is SocketException or DicomNetworkException)
        {
            throw SkipException.ForSkip("DICOM networking unavailable in this environment; skipping in-process DIMSE test.");
        }
    }

    public static DicomDataset CreateImageDataset(string sopClassUid, string sopUid, string studyUid, string seriesUid, string modality) => new()
    {
        { DicomTag.SOPClassUID, sopClassUid },
        { DicomTag.SOPInstanceUID, sopUid },
        { DicomTag.StudyInstanceUID, studyUid },
        { DicomTag.SeriesInstanceUID, seriesUid },
        { DicomTag.Modality, modality },
        { DicomTag.InstanceNumber, "1" },
    };

    /// <summary>Returns a free port that is deliberately left unbound, so connecting to it fails.</summary>
    public static int UnusedPort() => GetFreePort();

    /// <summary>Waits until <paramref name="server"/> reports it is listening, or fails the test.</summary>
    public static async Task WaitForListening(IDicomServer server)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!server.IsListening && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50).ConfigureAwait(false);
        }

        if (!server.IsListening)
        {
            throw new XunitException($"DICOM server failed to listen: {server.Exception}");
        }
    }

    public void Dispose()
    {
        _server?.Stop();
        _server = null;
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
