using Xunit;

namespace RadPlan.Connectors.DicomFolder.Tests;

public sealed class DicomFolderScannerTests
{
    [Fact]
    public async Task Scans_recursively_and_classifies_mixed_content()
    {
        using var folder = new TempDicomFolder();
        folder.Write("a/ct.dcm", SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.CtSopClass, "CT", "1.2.3", "1.2.3.1", "1.2.3.1.1"));
        folder.Write("a/b/mr.dcm", SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.MrSopClass, "MR", "1.2.4", "1.2.4.1", "1.2.4.1.1"));
        folder.Write("junk.txt", "hello"u8.ToArray());

        var scanner = new DicomFolderScanner();
        var entries = new List<FolderScanEntry>();
        await foreach (var entry in scanner.ScanAsync(folder.Root, recursive: true, "*"))
        {
            entries.Add(entry);
        }

        Assert.Equal(3, entries.Count);
        Assert.Equal(2, entries.Count(entry => entry.Outcome == ScanOutcome.Accepted));
        Assert.Equal(1, entries.Count(entry => entry.Outcome == ScanOutcome.Skipped));
        Assert.Contains(entries, entry => entry.RelativePath.EndsWith("ct.dcm", StringComparison.Ordinal));
        Assert.Contains(entries, entry => entry.RelativePath.EndsWith("mr.dcm", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reports_missing_root_as_failed_without_throwing()
    {
        var scanner = new DicomFolderScanner();
        var entries = new List<FolderScanEntry>();
        await foreach (var entry in scanner.ScanAsync("/definitely/not/a/real/root", recursive: true, "*"))
        {
            entries.Add(entry);
        }

        var failure = Assert.Single(entries);
        Assert.Equal(ScanOutcome.Failed, failure.Outcome);
        Assert.Contains("root_not_found", failure.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Does_not_recurse_when_recursive_is_false()
    {
        using var folder = new TempDicomFolder();
        folder.Write("top.dcm", SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.CtSopClass, "CT", "1.2.3", "1.2.3.1", "1.2.3.1.1"));
        folder.Write("sub/nested.dcm", SyntheticDicomFixture.CreateImage(SyntheticDicomFixture.CtSopClass, "CT", "1.2.4", "1.2.4.1", "1.2.4.1.1"));

        var scanner = new DicomFolderScanner();
        var entries = new List<FolderScanEntry>();
        await foreach (var entry in scanner.ScanAsync(folder.Root, recursive: false, "*"))
        {
            entries.Add(entry);
        }

        Assert.Single(entries);
        Assert.Equal("top.dcm", entries[0].RelativePath);
    }
}
