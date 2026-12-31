using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.DicomWeb.Tests;

public sealed class DicomWebConformanceTests
{
    [Fact]
    public void Declares_sop_classes_transfer_syntaxes_and_profiles()
    {
        Assert.NotEmpty(DicomWebConformance.SopClasses);
        Assert.Contains("1.2.840.10008.5.1.4.1.1.481.3", DicomWebConformance.SopClasses); // RT Structure Set
        Assert.Contains("1.2.840.10008.5.1.4.1.1.481.5", DicomWebConformance.SopClasses); // RT Plan

        Assert.Contains("1.2.840.10008.1.2.1", DicomWebConformance.TransferSyntaxes); // Explicit VR LE

        Assert.Contains("QIDO-RS", DicomWebConformance.Protocols);
        Assert.Contains("WADO-RS", DicomWebConformance.Protocols);
        Assert.Contains("STOW-RS", DicomWebConformance.Protocols);
    }

    [Fact]
    public async Task Reports_capabilities_with_query_retrieve_store_and_push()
    {
        var connector = new DicomWebSourceConnector(
            new DicomWebConnectorOptions { BaseUrl = "http://localhost/dicomweb" },
            new HttpClient(new TestDicomWebHandler()));

        var capabilities = await connector.GetCapabilitiesAsync();

        Assert.Equal(SourceKind.DicomWeb, capabilities.Kind);
        Assert.True(capabilities.SupportsQuery);
        Assert.True(capabilities.SupportsRetrieve);
        Assert.True(capabilities.SupportsStore);
        Assert.True(capabilities.SupportsPush);
        Assert.NotEmpty(capabilities.SupportedSopClasses);
        Assert.NotEmpty(capabilities.SupportedTransferSyntaxes);
    }
}
