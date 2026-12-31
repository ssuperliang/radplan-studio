using RadPlan.Connectors.DicomCommon;
using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.DicomFolder.Tests;

public sealed class DicomInstanceParserTests
{
    private readonly DicomInstanceParser _parser = new();

    [Fact]
    public void Parses_image_metadata_and_preserves_identity()
    {
        var bytes = SyntheticDicomFixture.CreateImage(
            SyntheticDicomFixture.CtSopClass, "CT", "1.2.826.0.1.3680043.10.555.1", "1.2.826.0.1.3680043.10.555.1.1", "1.2.826.0.1.3680043.10.555.1.1.1");

        var header = _parser.Parse("src-1", SourceKind.Folder, "ct/1.dcm", bytes);

        Assert.Equal("src-1", header.SourceId);
        Assert.Equal(SourceKind.Folder, header.Source);
        Assert.Equal(SyntheticDicomFixture.CtSopClass, header.SopClassUid);
        Assert.Equal("1.2.826.0.1.3680043.10.555.1.1.1", header.SopInstanceUid);
        Assert.Equal("CT", header.Modality);
        Assert.Equal("1.2.826.0.1.3680043.10.555.1", header.StudyInstanceUid);
        Assert.Equal("1.2.826.0.1.3680043.10.555.1.1", header.SeriesInstanceUid);
        Assert.Equal(SyntheticDicomFixture.PatientId, header.PatientId);
        Assert.Equal(SyntheticDicomFixture.PatientIdIssuer, header.PatientIdIssuer);
        Assert.Equal(SyntheticDicomFixture.PatientName, header.PatientName);
        Assert.Equal(SyntheticDicomFixture.PatientBirthDate, header.PatientBirthDate);
        Assert.Equal(SyntheticDicomFixture.PatientSex, header.PatientSex);
        Assert.Equal(bytes.Length, header.ByteLength);
        Assert.False(string.IsNullOrWhiteSpace(header.ChecksumSha256));
        Assert.Empty(header.Diagnostics);
    }

    [Fact]
    public void Computes_stable_checksum_over_raw_bytes()
    {
        var bytes = SyntheticDicomFixture.CreateImage(
            SyntheticDicomFixture.MrSopClass, "MR", "1.2.826.0.1.3680043.10.555.2", "1.2.826.0.1.3680043.10.555.2.1", "1.2.826.0.1.3680043.10.555.2.1.1");

        var first = _parser.Parse("a", SourceKind.Folder, "mr.dcm", bytes);
        var second = _parser.Parse("b", SourceKind.Folder, "mr.dcm", bytes);

        Assert.Equal(first.ChecksumSha256, second.ChecksumSha256);
        Assert.Equal(64, first.ChecksumSha256.Length);
    }

    [Fact]
    public void Extracts_nested_referenced_sop_instance_uids_from_rtss()
    {
        var bytes = SyntheticDicomFixture.CreateRtss(
            "1.2.826.0.1.3680043.10.555.3", "1.2.826.0.1.3680043.10.555.3.1", "1.2.826.0.1.3680043.10.555.3.1.9",
            "1.2.826.0.1.3680043.10.555.3.1.1", "1.2.826.0.1.3680043.10.555.3.1.2");

        var header = _parser.Parse("src-rtss", SourceKind.Folder, "rtss.dcm", bytes);

        Assert.Equal(SyntheticDicomFixture.RtStructureSetSopClass, header.SopClassUid);
        Assert.Contains("1.2.826.0.1.3680043.10.555.3.1.1", header.ReferencedSopInstanceUids);
        Assert.Contains("1.2.826.0.1.3680043.10.555.3.1.2", header.ReferencedSopInstanceUids);
    }

    [Fact]
    public void Extracts_referenced_structure_set_from_plan()
    {
        var bytes = SyntheticDicomFixture.CreateRtPlan(
            "1.2.826.0.1.3680043.10.555.4", "1.2.826.0.1.3680043.10.555.4.1", "1.2.826.0.1.3680043.10.555.4.1.1",
            "1.2.826.0.1.3680043.10.555.3.1.9");

        var header = _parser.Parse("src-plan", SourceKind.Folder, "plan.dcm", bytes);

        Assert.Equal(SyntheticDicomFixture.RtPlanSopClass, header.SopClassUid);
        Assert.Contains("1.2.826.0.1.3680043.10.555.3.1.9", header.ReferencedSopInstanceUids);
    }

    [Fact]
    public void Extracts_referenced_plan_from_dose()
    {
        var bytes = SyntheticDicomFixture.CreateRtDose(
            "1.2.826.0.1.3680043.10.555.5", "1.2.826.0.1.3680043.10.555.5.1", "1.2.826.0.1.3680043.10.555.5.1.1",
            "1.2.826.0.1.3680043.10.555.4.1.1");

        var header = _parser.Parse("src-dose", SourceKind.Folder, "dose.dcm", bytes);

        Assert.Equal(SyntheticDicomFixture.RtDoseSopClass, header.SopClassUid);
        Assert.Contains("1.2.826.0.1.3680043.10.555.4.1.1", header.ReferencedSopInstanceUids);
    }

    [Fact]
    public void Malformed_bytes_produce_a_parse_failed_diagnostic_instead_of_throwing()
    {
        var bytes = "not a dicom file"u8.ToArray();

        var header = _parser.Parse("src-bad", SourceKind.Folder, "bad.dcm", bytes);

        Assert.Equal("src-bad", header.SourceId);
        Assert.Contains(header.Diagnostics, diagnostic => diagnostic.Code == "dicom.parse_failed");
        Assert.Null(header.SopInstanceUid);
    }
}
