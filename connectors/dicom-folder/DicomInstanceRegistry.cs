using RadPlan.Modules.Interoperability.Contracts.Connectors;

namespace RadPlan.Connectors.DicomFolder;

/// <summary>Outcome of registering a discovered instance.</summary>
public enum RegistryOutcome
{
    /// <summary>The instance was registered (first sighting of its SOP Instance UID).</summary>
    Registered,

    /// <summary>An identical instance (same UID and content hash) was already registered; deduplicated.</summary>
    Duplicate,

    /// <summary>The same SOP Instance UID was seen with differing bytes; flagged, never overwritten.</summary>
    Collision,
}

/// <summary>One registered instance: its PHI-free summary plus the file path backing it.</summary>
public sealed record RegistryEntry(
    DicomObjectSummary Summary,
    string FilePath,
    string SopInstanceUid,
    string ChecksumSha256);

/// <summary>Result of a registry operation; <see cref="Diagnostic"/> is set on duplicate/collision.</summary>
public sealed record RegistryResult(RegistryOutcome Outcome, RegistryEntry? Entry, SourceDiagnostic? Diagnostic);

/// <summary>
/// In-memory instance registry keyed by SOP Instance UID. Enforces dedupe-by-identity-and-content
/// and flags UID collisions (same UID, differing bytes) without silently overwriting (architecture
/// v0.3 §4.1). Stateless across scans; the import pipeline (T2.2.4) owns persistence.
/// </summary>
public sealed class DicomInstanceRegistry
{
    private readonly List<RegistryEntry> _entries = [];
    private readonly Dictionary<string, RegistryEntry> _byUid = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RegistryEntry> _bySourceId = new(StringComparer.Ordinal);

    public int Count => _entries.Count;

    public RegistryResult Register(RegistryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (_bySourceId.TryGetValue(entry.Summary.SourceId, out var alreadyBySource))
        {
            return new RegistryResult(RegistryOutcome.Duplicate, alreadyBySource,
                new SourceDiagnostic("dicom.duplicate_source", $"Source id {entry.Summary.SourceId} is already registered."));
        }

        if (string.IsNullOrWhiteSpace(entry.SopInstanceUid))
        {
            _entries.Add(entry);
            _bySourceId[entry.Summary.SourceId] = entry;
            return new RegistryResult(RegistryOutcome.Registered, entry, null);
        }

        if (_byUid.TryGetValue(entry.SopInstanceUid, out var existing))
        {
            if (string.Equals(existing.ChecksumSha256, entry.ChecksumSha256, StringComparison.Ordinal))
            {
                _bySourceId[entry.Summary.SourceId] = existing;
                return new RegistryResult(RegistryOutcome.Duplicate, existing,
                    new SourceDiagnostic("dicom.duplicate_content", $"SOP Instance UID {entry.SopInstanceUid} already registered with identical content."));
            }

            // Collision: differing bytes under one UID. Keep the first registration, flag the second.
            return new RegistryResult(RegistryOutcome.Collision, existing,
                new SourceDiagnostic("dicom.uid_collision",
                    $"SOP Instance UID {entry.SopInstanceUid} has differing bytes: {existing.ChecksumSha256} vs {entry.ChecksumSha256}."));
        }

        _entries.Add(entry);
        _byUid[entry.SopInstanceUid] = entry;
        _bySourceId[entry.Summary.SourceId] = entry;
        return new RegistryResult(RegistryOutcome.Registered, entry, null);
    }

    public bool TryGetByUid(string sopInstanceUid, out RegistryEntry entry) => _byUid.TryGetValue(sopInstanceUid, out entry!);

    public bool TryGetBySourceId(string sourceId, out RegistryEntry entry) => _bySourceId.TryGetValue(sourceId, out entry!);

    public RegistryEntry? FindFirst(string? studyInstanceUid, string? seriesInstanceUid, string? sopInstanceUid)
    {
        // An explicit SOP Instance UID must match exactly; never fall back to study/series matching,
        // which could silently return a different object than the caller requested.
        if (!string.IsNullOrWhiteSpace(sopInstanceUid))
        {
            return _byUid.TryGetValue(sopInstanceUid, out var byUid) ? byUid : null;
        }

        foreach (var entry in _entries)
        {
            if (!string.IsNullOrWhiteSpace(seriesInstanceUid)
                && !string.Equals(entry.Summary.SeriesInstanceUid, seriesInstanceUid, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(studyInstanceUid)
                && !string.Equals(entry.Summary.StudyInstanceUid, studyInstanceUid, StringComparison.Ordinal))
            {
                continue;
            }

            return entry;
        }

        return null;
    }

    public IReadOnlyList<RegistryEntry> Entries => _entries;
}
