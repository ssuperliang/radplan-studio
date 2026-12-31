using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.DicomFolder.Tests;

public sealed class FolderSourceConnectorTests
{
    private static FolderSourceConnector Connector(string root, CollectingLogger<FolderSourceConnector>? logger = null) =>
        new(new DicomFolderOptions { RootPath = root }, logger);

    private static async Task<List<DicomObjectSummary>> DiscoverAsync(FolderSourceConnector connector)
    {
        var summaries = new List<DicomObjectSummary>();
        await foreach (var summary in connector.DiscoverAsync(null))
        {
            summaries.Add(summary);
        }

        return summaries;
    }

    [Fact]
    public async Task Discovers_mixed_images_rtss_plan_and_dose_with_diagnostics()
    {
        using var folder = new TempDicomFolder();
        folder.Write("ct.dcm", SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.CtSopClass, "CT", "1.2.3", "1.2.3.1", "1.2.3.1.1"));
        folder.Write("mr.dcm", SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.MrSopClass, "MR", "1.2.3", "1.2.3.2", "1.2.3.2.1"));
        folder.Write("rtss.dcm", SyntheticDicomFixture.CreateRtss("1.2.3", "1.2.3.3", "1.2.3.3.1", "1.2.3.1.1", "1.2.3.2.1"));
        folder.Write("plan.dcm", SyntheticDicomFixture.CreateRtPlan("1.2.3", "1.2.3.4", "1.2.3.4.1", "1.2.3.3.1"));
        folder.Write("dose.dcm", SyntheticDicomFixture.CreateRtDose("1.2.3", "1.2.3.5", "1.2.3.5.1", "1.2.3.4.1"));
        folder.Write("readme.txt", "not dicom"u8.ToArray());

        var connector = Connector(folder.Root);
        var summaries = await DiscoverAsync(connector);

        Assert.Equal(5, summaries.Count);
        Assert.Contains(summaries, summary => summary.Modality == "CT");
        Assert.Contains(summaries, summary => summary.Modality == "MR");
        Assert.Contains(summaries, summary => summary.SopClassUid == SyntheticDicomFixture.RtStructureSetSopClass);
        Assert.Contains(summaries, summary => summary.SopClassUid == SyntheticDicomFixture.RtPlanSopClass);
        Assert.Contains(summaries, summary => summary.SopClassUid == SyntheticDicomFixture.RtDoseSopClass);
    }

    [Fact]
    public async Task Fetches_bytes_by_sop_instance_uid()
    {
        using var folder = new TempDicomFolder();
        var bytes = SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.CtSopClass, "CT", "1.2.3", "1.2.3.1", "1.2.3.1.1");
        folder.Write("ct.dcm", bytes);

        var connector = Connector(folder.Root);
        _ = await DiscoverAsync(connector);

        var result = await connector.FetchAsync(new DicomFetchRequest("1.2.3", "1.2.3.1", "1.2.3.1.1"));

        Assert.Equal("1.2.3.1.1", result.Summary.SopInstanceUid);
        Assert.Equal(bytes, result.Bytes);
        Assert.Equal("CT", result.Header.Modality);
    }

    [Fact]
    public async Task Fetch_of_undiscovered_instance_is_a_typed_not_found()
    {
        using var folder = new TempDicomFolder();
        folder.Write("ct.dcm", SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.CtSopClass, "CT", "1.2.3", "1.2.3.1", "1.2.3.1.1"));

        var connector = Connector(folder.Root);
        _ = await DiscoverAsync(connector);

        await Assert.ThrowsAsync<ConnectorNotFoundException>(
            () => connector.FetchAsync(new DicomFetchRequest("1.2.3", null, "9.9.9")));
    }

    [Fact]
    public async Task Flags_uid_collision_during_discovery_without_overwriting()
    {
        using var folder = new TempDicomFolder();
        // Same SOP Instance UID, different bytes (series description differs).
        var image = SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.CtSopClass, "CT", "1.2.3", "1.2.3.1", "1.2.3.1.1");
        var mutated = SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.CtSopClass, "CT", "1.2.3", "1.2.3.1", "1.2.3.1.1", seriesDescription: "Different content");
        folder.Write("a.dcm", image);
        folder.Write("b.dcm", mutated);

        var logger = new CollectingLogger<FolderSourceConnector>();
        var connector = Connector(folder.Root, logger);

        var summaries = await DiscoverAsync(connector);

        // Both files are discovered (neither silently dropped); the collision is flagged in the log.
        Assert.Equal(2, summaries.Count);
        Assert.Contains(logger.Entries, entry =>
            entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning &&
            entry.Message.Contains("collision", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Declares_read_only_capabilities_and_rejects_import()
    {
        using var folder = new TempDicomFolder();
        var connector = Connector(folder.Root);

        var capabilities = await connector.GetCapabilitiesAsync();
        Assert.True(capabilities.SupportsRetrieve);
        Assert.False(capabilities.SupportsQuery);
        Assert.False(capabilities.SupportsPush);
        Assert.False(capabilities.SupportsStore);

        await Assert.ThrowsAsync<ConnectorNotSupportedException>(
            () => connector.ImportAsync(new DicomImportRequest([])));
        Assert.Throws<ConnectorNotSupportedException>(() => connector.QueryAsync(new SourceQuery()));
    }
}
