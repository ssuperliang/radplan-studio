namespace RadPlan.Connectors.CustomApi.Tests;

using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

/// <summary>
/// T2.3.2 schema mapping tests: the manifest→header mapping validates required fields, UID
/// syntax and frame-of-reference presence (spatial modalities), never invents values, and
/// verifies declared checksums fail-closed. Diagnostics drive staging quarantine downstream.
/// </summary>
public sealed class CustomApiSchemaMapperTests
{
    [Fact]
    public void Valid_ct_manifest_maps_all_fields()
    {
        var bytes = FakeCustomApiServer.Payload(0x01);
        var manifest = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.3",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.4",
            bytes,
            referenced: ["1.2.826.0.1.3680043.8.498.9"]);

        var header = CustomApiSchemaMapper.Map("source-1", manifest, bytes);

        Assert.Equal(SourceKind.CustomApi, header.Source);
        Assert.Equal("EXT-PID-0001", header.PatientId);
        Assert.Equal("EXT-ISSUER", header.PatientIdIssuer);
        Assert.Equal("1.2.826.0.1.3680043.8.498.1", header.StudyInstanceUid);
        Assert.Equal("1.2.826.0.1.3680043.8.498.2", header.SeriesInstanceUid);
        Assert.Equal("1.2.826.0.1.3680043.8.498.3", header.SopInstanceUid);
        Assert.Equal("CT", header.Modality);
        Assert.Equal("1.2.840.10008.1.2.1", header.TransferSyntaxUid);
        Assert.Equal("1.2.826.0.1.3680043.8.498.4", header.FrameOfReferenceUid);
        Assert.Equal(["1.2.826.0.1.3680043.8.498.9"], header.ReferencedSopInstanceUids);
        Assert.Equal(bytes.LongLength, header.ByteLength);
        Assert.Equal(FakeCustomApiServer.ChecksumOf(bytes), header.ChecksumSha256);
        Assert.Empty(header.Diagnostics);
    }

    [Fact]
    public void Missing_required_fields_become_diagnostics_not_exceptions()
    {
        var bytes = FakeCustomApiServer.Payload(0x02);
        var manifest = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.3",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.4",
            bytes) with
        {
            PatientIdentifier = null,
            SopClassUid = null,
            Modality = null,
        };

        var header = CustomApiSchemaMapper.Map("source-2", manifest, bytes);

        var codes = header.Diagnostics.Select(d => d.Code).ToList();
        Assert.Contains("customapi.field_missing", codes);
        Assert.Null(header.PatientId);
        Assert.Null(header.Modality);
    }

    [Fact]
    public void Invalid_uid_syntax_is_flagged()
    {
        var bytes = FakeCustomApiServer.Payload(0x03);
        var manifest = FakeCustomApiServer.Manifest(
            "not-a-uid..",
            "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1",
            "1.2.826.0.1.3680043.8.498.4",
            bytes);

        var header = CustomApiSchemaMapper.Map("source-3", manifest, bytes);

        Assert.Contains(header.Diagnostics, d => d.Code == "customapi.uid_invalid");
        Assert.Null(header.SopInstanceUid);
    }

    [Fact]
    public void Spatial_modality_requires_frame_of_reference()
    {
        var bytes = FakeCustomApiServer.Payload(0x04);
        var withFrame = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.3", "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.4", bytes);
        var withoutFrame = withFrame with { FrameOfReferenceUid = null, Modality = "MR" };

        Assert.Empty(CustomApiSchemaMapper.Map("a", withFrame, bytes).Diagnostics);
        Assert.Contains(
            CustomApiSchemaMapper.Map("b", withoutFrame, bytes).Diagnostics,
            d => d.Code == "customapi.frame_of_reference_missing");
    }

    [Fact]
    public void Non_spatial_modality_without_frame_of_reference_maps_cleanly()
    {
        var bytes = FakeCustomApiServer.Payload(0x05);
        var manifest = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.3", "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.4", bytes, modality: "SR")
            with { FrameOfReferenceUid = null };

        Assert.DoesNotContain(
            CustomApiSchemaMapper.Map("c", manifest, bytes).Diagnostics,
            d => d.Code == "customapi.frame_of_reference_missing");
    }

    [Fact]
    public void Declared_checksum_mismatch_fails_closed()
    {
        var bytes = FakeCustomApiServer.Payload(0x06);
        var manifest = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.3", "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.4", bytes)
            with { ChecksumSha256 = new string('0', 64) };

        Assert.Throws<ConnectorIntegrityException>(
            () => CustomApiSchemaMapper.Map("source-6", manifest, bytes));
    }

    [Fact]
    public void List_view_without_bytes_skips_checksum_verification()
    {
        var bytes = FakeCustomApiServer.Payload(0x07);
        var manifest = FakeCustomApiServer.Manifest(
            "1.2.826.0.1.3680043.8.498.3", "1.2.826.0.1.3680043.8.498.2",
            "1.2.826.0.1.3680043.8.498.1", "1.2.826.0.1.3680043.8.498.4", bytes);

        var header = CustomApiSchemaMapper.Map("source-7", manifest, [], verifyChecksum: false);
        Assert.Empty(header.Diagnostics);
    }
}
