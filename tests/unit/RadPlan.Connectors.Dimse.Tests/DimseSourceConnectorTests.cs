using FellowOakDicom;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.Dimse.Tests;

public sealed class DimseSourceConnectorTests
{
    private static DimseSourceConnector ConnectorTo(DimseTestEnvironment environment, int maxRetries = 0) => new(
        new DimseConnectorOptions
        {
            CallingAeTitle = "RADPLAN",
            RemoteAeTitle = "TEST-AE",
            RemoteHost = "127.0.0.1",
            RemotePort = environment.Port,
            MaxRetries = maxRetries,
            RetryDelayMilliseconds = 0,
        });

    private static void ResetFixtures()
    {
        TestDimseServer.FindResults.Clear();
        TestDimseServer.StoredObjects.Clear();
    }

    [Fact]
    public async Task Echo_reports_ready_against_live_server()
    {
        using var environment = DimseTestEnvironment.Start();
        var connector = ConnectorTo(environment);

        var status = await connector.GetStatusAsync();

        Assert.Equal("Ready", status.State);
    }

    [Fact]
    public async Task Query_returns_study_level_summaries()
    {
        using var environment = DimseTestEnvironment.Start();
        ResetFixtures();
        TestDimseServer.FindResults.Add(DimseTestEnvironment.CreateImageDataset(
            SyntheticSopClass.Ct, "1.2.3.4.1", "1.2.3.4", "1.2.3.4.5", "CT"));
        TestDimseServer.FindResults.Add(DimseTestEnvironment.CreateImageDataset(
            SyntheticSopClass.Mr, "1.2.3.4.2", "1.2.3.4", "1.2.3.4.6", "MR"));

        var connector = ConnectorTo(environment);
        var summaries = new List<DicomObjectSummary>();
        await foreach (var summary in connector.QueryAsync(new SourceQuery()))
        {
            summaries.Add(summary);
        }

        Assert.Equal(2, summaries.Count);
        Assert.Contains(summaries, summary => summary.Modality == "CT");
        Assert.Contains(summaries, summary => summary.Modality == "MR");
    }

    [Fact]
    public async Task Fetch_retrieves_instance_bytes_and_header()
    {
        using var environment = DimseTestEnvironment.Start();
        ResetFixtures();
        TestDimseServer.FindResults.Add(DimseTestEnvironment.CreateImageDataset(
            SyntheticSopClass.Ct, "1.2.3.5.1", "1.2.3.5", "1.2.3.5.6", "CT"));

        var connector = ConnectorTo(environment);
        var result = await connector.FetchAsync(new DicomFetchRequest("1.2.3.5", "1.2.3.5.6", "1.2.3.5.1"));

        Assert.Equal("1.2.3.5.1", result.Header.SopInstanceUid);
        Assert.Equal("CT", result.Header.Modality);
        Assert.NotEmpty(result.Bytes);
        Assert.False(string.IsNullOrWhiteSpace(result.Header.ChecksumSha256));
    }

    [Fact]
    public async Task Import_pushes_instances_to_remote()
    {
        using var environment = DimseTestEnvironment.Start();
        ResetFixtures();

        var dataset = DimseTestEnvironment.CreateImageDataset(SyntheticSopClass.Ct, "1.2.3.6.1", "1.2.3.6", "1.2.3.6.7", "CT");
        var bytes = Serialize(dataset);

        var connector = ConnectorTo(environment);
        var result = await connector.ImportAsync(new DicomImportRequest(
            [new DicomImportPayload("payload-1", bytes)]));

        Assert.Contains("payload-1", result.AcceptedSourceIds);
        Assert.Single(TestDimseServer.StoredObjects);
        Assert.Equal("1.2.3.6.1", TestDimseServer.StoredObjects[0].GetSingleValue<string>(DicomTag.SOPInstanceUID));
    }

    [Fact]
    public async Task Echo_reports_error_state_when_remote_is_unreachable()
    {
        var connector = new DimseSourceConnector(new DimseConnectorOptions
        {
            RemoteHost = "127.0.0.1",
            RemotePort = DimseTestEnvironment.UnusedPort(),
            RemoteAeTitle = "NOBODY",
            MaxRetries = 0,
        });

        var status = await connector.GetStatusAsync();

        Assert.Equal("Error", status.State);
        Assert.NotNull(status.Detail);
    }

    [Fact]
    public async Task Query_fails_with_typed_transient_exception_when_remote_is_unreachable()
    {
        var connector = new DimseSourceConnector(new DimseConnectorOptions
        {
            RemoteHost = "127.0.0.1",
            RemotePort = DimseTestEnvironment.UnusedPort(),
            RemoteAeTitle = "NOBODY",
            MaxRetries = 0,
        });

        await Assert.ThrowsAsync<ConnectorTransientException>(async () =>
        {
            await foreach (var _ in connector.QueryAsync(new SourceQuery()))
            {
            }
        });
    }

    [Fact]
    public async Task Store_receiver_hands_received_objects_to_handler()
    {
        var received = new List<DicomDataset>();
        var port = DimseTestEnvironment.UnusedPort();
        using var receiver = DimseStoreReceiver.Start(
            port, request => { received.Add(request.File!.Dataset); return Task.CompletedTask; });

        await DimseTestEnvironment.WaitForListening(receiver);

        var dataset = DimseTestEnvironment.CreateImageDataset(SyntheticSopClass.Ct, "1.2.3.7.1", "1.2.3.7", "1.2.3.7.8", "CT");
        var bytes = Serialize(dataset);

        var connector = new DimseSourceConnector(new DimseConnectorOptions
        {
            CallingAeTitle = "RADPLAN",
            RemoteAeTitle = "TEST-AE",
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            MaxRetries = 0,
            RetryDelayMilliseconds = 0,
        });

        var result = await connector.ImportAsync(new DicomImportRequest([new DicomImportPayload("p", bytes)]));

        Assert.Single(received);
        Assert.Contains("p", result.AcceptedSourceIds);
    }

    private static byte[] Serialize(DicomDataset dataset)
    {
        using var stream = new MemoryStream();
        new DicomFile(dataset).Save(stream);
        return stream.ToArray();
    }

    private static class SyntheticSopClass
    {
        public const string Ct = "1.2.840.10008.5.1.4.1.1.2";
        public const string Mr = "1.2.840.10008.5.1.4.1.1.4";
    }
}
