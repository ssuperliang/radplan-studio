namespace RadPlan.Connectors.Conformance.Tests;

using RadPlan.Connectors.CustomApi;
using RadPlan.Connectors.DicomFolder;
using RadPlan.Connectors.DicomWeb;
using RadPlan.Connectors.Dimse;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

/// <summary>
/// T2.3.1 conformance tests: the connector SDK contract (versioning, provenance, capability
/// consistency, pre-flight operation rules). The mock provider must pass; every shipped adapter
/// must declare provenance + capabilities that pass. Pure contract checks — no network.
/// </summary>
public sealed class ConnectorSdkConformanceTests
{
    [Fact]
    public async Task Mock_provider_passes_conformance()
    {
        var connector = new MockSourceConnector();

        var capabilities = await connector.GetCapabilitiesAsync();
        var provenanceDiagnostics = ConnectorSdkConformance.ValidateProvenance(capabilities.Provenance, connector.Kind);
        var capabilityDiagnostics = ConnectorSdkConformance.ValidateCapabilities(capabilities);

        Assert.DoesNotContain(provenanceDiagnostics, d => d.Severity == ConnectorSdkDiagnosticSeverity.Error);
        Assert.DoesNotContain(capabilityDiagnostics, d => d.Severity == ConnectorSdkDiagnosticSeverity.Error);
    }

    [Fact]
    public async Task Shipped_adapters_declare_conformant_provenance_and_capabilities()
    {
        var adapters = new List<(ISourceConnector Connector, SourceKind Kind)>
        {
            (new FolderSourceConnector(new DicomFolderOptions { RootPath = "/nonexistent-for-conformance" }), SourceKind.Folder),
            (new DimseSourceConnector(new DimseConnectorOptions()), SourceKind.Dimse),
            (new DicomWebSourceConnector(new DicomWebConnectorOptions(), new HttpClient()), SourceKind.DicomWeb),
            (new CustomApiSourceConnector(
                new CustomApiConnectorOptions { BaseUrl = "https://conformance.invalid/api/v1" },
                new HttpClient()), SourceKind.CustomApi),
        };

        foreach (var (connector, kind) in adapters)
        {
            var capabilities = await connector.GetCapabilitiesAsync();
            var provenanceDiagnostics = ConnectorSdkConformance.ValidateProvenance(capabilities.Provenance, kind);
            var capabilityDiagnostics = ConnectorSdkConformance.ValidateCapabilities(capabilities);

            Assert.True(
                provenanceDiagnostics.Count == 0,
                $"{kind} provenance diagnostics: {string.Join("; ", provenanceDiagnostics)}");
            Assert.True(
                capabilityDiagnostics.Count == 0,
                $"{kind} capability diagnostics: {string.Join("; ", capabilityDiagnostics)}");
            Assert.Equal(ConnectorSdkContracts.Version, capabilities.SdkVersion);
        }
    }

    [Fact]
    public void Version_parsing_rejects_malformed_versions()
    {
        Assert.False(ConnectorSdkContracts.TryParseVersion(null, out _, out _, out _));
        Assert.False(ConnectorSdkContracts.TryParseVersion("", out _, out _, out _));
        Assert.False(ConnectorSdkContracts.TryParseVersion("1", out _, out _, out _));
        Assert.False(ConnectorSdkContracts.TryParseVersion("1.x.0", out _, out _, out _));
        Assert.False(ConnectorSdkContracts.TryParseVersion("1.0.0.0", out _, out _, out _));
        Assert.True(ConnectorSdkContracts.TryParseVersion("1.0.0", out var major, out var minor, out var patch));
        Assert.Equal((1, 0, 0), (major, minor, patch));
        Assert.True(ConnectorSdkContracts.TryParseVersion("1.2", out major, out minor, out patch));
        Assert.Equal((1, 2, 0), (major, minor, patch));
    }

    [Fact]
    public void Major_mismatch_is_an_error_and_minor_drift_is_a_warning()
    {
        var same = new ConnectorProvenance("adapter", "1.0.0", ConnectorSdkContracts.Version, SourceKind.CustomApi);
        var minor = new ConnectorProvenance("adapter", "1.0.0", "1.99.0", SourceKind.CustomApi);
        var major = new ConnectorProvenance("adapter", "1.0.0", "2.0.0", SourceKind.CustomApi);

        Assert.Empty(ConnectorSdkConformance.ValidateProvenance(same, SourceKind.CustomApi));
        var minorDiagnostics = ConnectorSdkConformance.ValidateProvenance(minor, SourceKind.CustomApi);
        Assert.Contains(minorDiagnostics, d => d.Code == "sdk.minor_drift" && d.Severity == ConnectorSdkDiagnosticSeverity.Warning);
        var majorDiagnostics = ConnectorSdkConformance.ValidateProvenance(major, SourceKind.CustomApi);
        Assert.Contains(majorDiagnostics, d => d.Code == "sdk.major_mismatch" && d.Severity == ConnectorSdkDiagnosticSeverity.Error);
    }

    [Fact]
    public void Missing_or_malformed_provenance_is_an_error()
    {
        var missing = ConnectorSdkConformance.ValidateProvenance(null, SourceKind.CustomApi);
        Assert.Contains(missing, d => d.Code == "sdk.provenance_missing" && d.Severity == ConnectorSdkDiagnosticSeverity.Error);

        var noName = new ConnectorProvenance("", "1.0.0", ConnectorSdkContracts.Version, SourceKind.CustomApi);
        Assert.Contains(ConnectorSdkConformance.ValidateProvenance(noName, SourceKind.CustomApi), d => d.Code == "sdk.adapter_name_missing");

        var badVersion = new ConnectorProvenance("adapter", "1.0.0", "not-a-version", SourceKind.CustomApi);
        Assert.Contains(ConnectorSdkConformance.ValidateProvenance(badVersion, SourceKind.CustomApi), d => d.Code == "sdk.version_malformed");

        var kindMismatch = new ConnectorProvenance("adapter", "1.0.0", ConnectorSdkContracts.Version, SourceKind.Dimse);
        Assert.Contains(ConnectorSdkConformance.ValidateProvenance(kindMismatch, SourceKind.CustomApi), d => d.Code == "sdk.kind_mismatch");
    }

    [Fact]
    public void Capability_inconsistencies_are_flagged()
    {
        var nullLists = new SourceCapabilities(
            SourceKind.CustomApi,
            SupportedSopClasses: null!,
            SupportedTransferSyntaxes: null!,
            SupportsQuery: true,
            SupportsRetrieve: true,
            SupportsStore: false,
            SupportsPush: false,
            Protocols: null!);
        var diagnostics = ConnectorSdkConformance.ValidateCapabilities(nullLists);
        Assert.Contains(diagnostics, d => d.Code == "sdk.sop_classes_null");
        Assert.Contains(diagnostics, d => d.Code == "sdk.transfer_syntaxes_null");
        Assert.Contains(diagnostics, d => d.Code == "sdk.protocols_null");

        var retrieveWithoutSyntaxes = new SourceCapabilities(
            SourceKind.CustomApi,
            SupportedSopClasses: ["1.2.840.10008.5.1.4.1.1.2"],
            SupportedTransferSyntaxes: [],
            SupportsQuery: false,
            SupportsRetrieve: true,
            SupportsStore: false,
            SupportsPush: false,
            Protocols: ["mock"]);
        Assert.Contains(
            ConnectorSdkConformance.ValidateCapabilities(retrieveWithoutSyntaxes),
            d => d.Code == "sdk.transfer_syntaxes_empty" && d.Severity == ConnectorSdkDiagnosticSeverity.Error);

        var noProtocols = new SourceCapabilities(
            SourceKind.CustomApi,
            SupportedSopClasses: ["1.2.840.10008.5.1.4.1.1.2"],
            SupportedTransferSyntaxes: ["1.2.840.10008.1.2.1"],
            SupportsQuery: true,
            SupportsRetrieve: false,
            SupportsStore: false,
            SupportsPush: false,
            Protocols: []);
        Assert.Contains(
            ConnectorSdkConformance.ValidateCapabilities(noProtocols),
            d => d.Code == "sdk.protocols_empty" && d.Severity == ConnectorSdkDiagnosticSeverity.Warning);
    }

    [Fact]
    public void Operation_pre_flight_matches_declared_capabilities()
    {
        var capabilities = new SourceCapabilities(
            SourceKind.CustomApi,
            SupportedSopClasses: ["1.2.840.10008.5.1.4.1.1.2"],
            SupportedTransferSyntaxes: ["1.2.840.10008.1.2.1"],
            SupportsQuery: true,
            SupportsRetrieve: true,
            SupportsStore: false,
            SupportsPush: false,
            Protocols: ["mock"]);

        Assert.True(ConnectorSdkConformance.CheckOperationAllowed(capabilities, ConnectorOperation.Discover, out _));
        Assert.True(ConnectorSdkConformance.CheckOperationAllowed(capabilities, ConnectorOperation.Query, out _));
        Assert.True(ConnectorSdkConformance.CheckOperationAllowed(capabilities, ConnectorOperation.Retrieve, out _));
        Assert.False(ConnectorSdkConformance.CheckOperationAllowed(capabilities, ConnectorOperation.Store, out var storeReason));
        Assert.Equal("sdk.operation_store_unsupported", storeReason);
        Assert.False(ConnectorSdkConformance.CheckOperationAllowed(capabilities, ConnectorOperation.Push, out var pushReason));
        Assert.Equal("sdk.operation_push_unsupported", pushReason);
    }

    [Fact]
    public async Task Mock_provider_implements_the_full_port()
    {
        var header = new DicomInstanceHeader(
            SourceId: "mock-1",
            Source: SourceKind.CustomApi,
            PatientId: "PID-1",
            PatientIdIssuer: "ISSUER",
            PatientName: null,
            PatientBirthDate: null,
            PatientSex: null,
            StudyInstanceUid: "1.2.826.0.1.3680043.8.498.1",
            SeriesInstanceUid: "1.2.826.0.1.3680043.8.498.2",
            StudyDate: null,
            StudyDescription: null,
            SeriesDescription: null,
            SopInstanceUid: "1.2.826.0.1.3680043.8.498.3",
            SopClassUid: "1.2.840.10008.5.1.4.1.1.2",
            Modality: "CT",
            TransferSyntaxUid: "1.2.840.10008.1.2.1",
            InstanceNumber: "1",
            FrameOfReferenceUid: "1.2.826.0.1.3680043.8.498.4",
            ReferencedSopInstanceUids: [],
            ByteLength: 4,
            ChecksumSha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            SourceLocation: "mock://objects/1",
            Diagnostics: []);
        var connector = new MockSourceConnector(objects: new Dictionary<string, (DicomInstanceHeader, byte[])>
        {
            ["1.2.826.0.1.3680043.8.498.3"] = (header, [1, 2, 3, 4]),
        });

        var discovered = new List<DicomObjectSummary>();
        await foreach (var summary in connector.DiscoverAsync(new SourceDiscoveryRequest()))
        {
            discovered.Add(summary);
        }

        var queried = new List<DicomObjectSummary>();
        await foreach (var summary in connector.QueryAsync(new SourceQuery(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Modality"] = "CT" })))
        {
            queried.Add(summary);
        }

        var emptyQuery = new List<DicomObjectSummary>();
        await foreach (var summary in connector.QueryAsync(new SourceQuery(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Modality"] = "MR" })))
        {
            emptyQuery.Add(summary);
        }

        var fetch = await connector.FetchAsync(new DicomFetchRequest(
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.3"));

        var push = await connector.ImportAsync(new DicomImportRequest([new DicomImportPayload("mock-1", [1, 2, 3, 4])]));
        await connector.CancelAsync("op-1");

        Assert.Single(discovered);
        Assert.Single(queried);
        Assert.Empty(emptyQuery);
        Assert.Equal([1, 2, 3, 4], fetch.Bytes);
        Assert.Empty(push.AcceptedSourceIds);
        Assert.Contains("mock-1", push.RejectedSourceIds);
        Assert.Equal(["op-1"], connector.CancelledOperations);
        Assert.Single(connector.Imports);
    }
}
