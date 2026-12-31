using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.Dimse.Tests;

public sealed class DimseConformanceTests
{
    [Fact]
    public void Declares_sop_classes_transfer_syntaxes_and_protocols()
    {
        Assert.NotEmpty(DimseConformance.SopClasses);
        Assert.Contains("1.2.840.10008.5.1.4.1.1.481.3", DimseConformance.SopClasses); // RT Structure Set
        Assert.Contains("1.2.840.10008.5.1.4.1.1.481.5", DimseConformance.SopClasses); // RT Plan

        Assert.Contains("1.2.840.10008.1.2.1", DimseConformance.TransferSyntaxes); // Explicit VR LE
        Assert.Contains("1.2.840.10008.1.2", DimseConformance.TransferSyntaxes);    // Implicit VR LE

        Assert.Contains("C-ECHO", DimseConformance.Protocols);
        Assert.Contains("C-FIND", DimseConformance.Protocols);
        Assert.Contains("C-MOVE", DimseConformance.Protocols);
        Assert.Contains("C-GET", DimseConformance.Protocols);
        Assert.Contains("C-STORE", DimseConformance.Protocols);
    }

    [Fact]
    public async Task Reports_capabilities_with_query_retrieve_store_and_push()
    {
        var connector = new DimseSourceConnector(new DimseConnectorOptions());

        var capabilities = await connector.GetCapabilitiesAsync();

        Assert.Equal(SourceKind.Dimse, capabilities.Kind);
        Assert.True(capabilities.SupportsQuery);
        Assert.True(capabilities.SupportsRetrieve);
        Assert.True(capabilities.SupportsStore);
        Assert.True(capabilities.SupportsPush);
        Assert.NotEmpty(capabilities.SupportedSopClasses);
        Assert.NotEmpty(capabilities.SupportedTransferSyntaxes);
    }
}
