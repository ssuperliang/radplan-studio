using RadPlan.Modules.Interoperability.Contracts.Connectors;
using Xunit;

namespace RadPlan.Connectors.DicomFolder.Tests;

public sealed class DicomInstanceRegistryTests
{
    private static RegistryEntry Entry(string sourceId, string sopUid, string checksum, string studyUid = "study", string seriesUid = "series")
    {
        var summary = new DicomObjectSummary(
            sourceId, SourceKind.Folder, studyUid, seriesUid, sopUid, "1.2.840.10008.5.1.4.1.1.2", "CT", null, 100, checksum);
        return new RegistryEntry(summary, $"/tmp/{sourceId}.dcm", sopUid, checksum);
    }

    [Fact]
    public void Registers_first_sighting()
    {
        var registry = new DicomInstanceRegistry();

        var result = registry.Register(Entry("s1", "1.2.3", "aa"));

        Assert.Equal(RegistryOutcome.Registered, result.Outcome);
        Assert.Equal(1, registry.Count);
        Assert.True(registry.TryGetByUid("1.2.3", out _));
    }

    [Fact]
    public void Deduplicates_same_uid_with_identical_content()
    {
        var registry = new DicomInstanceRegistry();

        registry.Register(Entry("s1", "1.2.3", "aa"));
        var result = registry.Register(Entry("s2", "1.2.3", "aa"));

        Assert.Equal(RegistryOutcome.Duplicate, result.Outcome);
        Assert.Equal(1, registry.Count);
    }

    [Fact]
    public void Flags_uid_collision_and_does_not_overwrite()
    {
        var registry = new DicomInstanceRegistry();

        registry.Register(Entry("s1", "1.2.3", "aa"));
        var result = registry.Register(Entry("s2", "1.2.3", "bb"));

        Assert.Equal(RegistryOutcome.Collision, result.Outcome);
        Assert.NotNull(result.Diagnostic);
        Assert.Equal("dicom.uid_collision", result.Diagnostic!.Code);

        // The first registration remains authoritative; the colliding entry is not stored.
        Assert.True(registry.TryGetByUid("1.2.3", out var retained));
        Assert.Equal("s1", retained.Summary.SourceId);
        Assert.Equal("aa", retained.ChecksumSha256);
        Assert.Equal(1, registry.Count);
    }

    [Fact]
    public void Finds_by_study_series_or_sop()
    {
        var registry = new DicomInstanceRegistry();
        registry.Register(Entry("s1", "1.2.3", "aa", studyUid: "study-1", seriesUid: "series-1"));

        Assert.NotNull(registry.FindFirst(null, null, "1.2.3"));
        Assert.NotNull(registry.FindFirst("study-1", "series-1", null));
        Assert.Null(registry.FindFirst("missing-study", null, null));
    }
}
