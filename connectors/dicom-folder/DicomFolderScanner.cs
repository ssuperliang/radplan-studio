using System.Runtime.CompilerServices;
using RadPlan.Connectors.DicomCommon;

namespace RadPlan.Connectors.DicomFolder;

/// <summary>
/// Result of scanning one candidate file: a relative path plus a PHI-free outcome. Files that are
/// not DICOM Part 10 are reported as <see cref="ScanOutcome.Skipped"/> rather than failing the scan,
/// so a mixed folder (images, RT objects, junk files) imports with diagnostics instead of aborting.
/// </summary>
public readonly record struct FolderScanEntry(string RelativePath, ScanOutcome Outcome, string? Detail);

/// <summary>Outcome of a single candidate file during a folder scan.</summary>
public enum ScanOutcome
{
    /// <summary>The file was accepted as DICOM Part 10 and parsed.</summary>
    Accepted,

    /// <summary>The file is not DICOM Part 10 and was skipped with a PHI-free diagnostic.</summary>
    Skipped,

    /// <summary>The file looked like DICOM but failed to parse; reported without corrupting state.</summary>
    Failed,
}

/// <summary>
/// Recursive folder scanner. Enumerates candidate files under a root, pre-filters by the Part 10
/// magic and yields per-file outcomes so the connector can parse accepted files and surface
/// skips/failures as actionable diagnostics. Unreadable directories and files are reported as
/// <see cref="ScanOutcome.Failed"/> entries with sanitized detail (no PHI, no absolute paths beyond
/// the configured root).
/// </summary>
public sealed class DicomFolderScanner
{
    /// <summary>
    /// Enumerates candidate files. Yields one entry per file; never throws for IO/access errors —
    /// those become <see cref="ScanOutcome.Failed"/> entries so an interrupted or partially readable
    /// tree still produces a diagnosable result.
    /// </summary>
    public async IAsyncEnumerable<FolderScanEntry> ScanAsync(
        string rootPath,
        bool recursive,
        string searchPattern,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var root = Path.GetFullPath(rootPath);
        if (!Directory.Exists(root))
        {
            yield return new FolderScanEntry(rootPath, ScanOutcome.Failed, "folder_scan.root_not_found: configured root does not exist.");
            yield break;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
        };

        string[] files;
        FolderScanEntry? enumerationFailure = null;
        try
        {
            files = Directory.EnumerateFiles(root, string.IsNullOrWhiteSpace(searchPattern) ? "*" : searchPattern, options).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            files = [];
            enumerationFailure = new FolderScanEntry(root, ScanOutcome.Failed, $"folder_scan.enumeration_failed: {ex.GetType().Name}.");
        }

        if (enumerationFailure is not null)
        {
            yield return enumerationFailure.Value;
            yield break;
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(root, file);
            yield return ScanFile(file, relative);
        }
    }

    private static FolderScanEntry ScanFile(string file, string relative)
    {
        bool part10;
        try
        {
            part10 = DicomPart10Detector.IsPart10File(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FolderScanEntry(relative, ScanOutcome.Failed, $"folder_scan.unreadable: {ex.GetType().Name}.");
        }

        if (!part10)
        {
            return new FolderScanEntry(relative, ScanOutcome.Skipped, "folder_scan.not_part10: no DICM magic.");
        }

        return new FolderScanEntry(relative, ScanOutcome.Accepted, null);
    }
}
