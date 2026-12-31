using Microsoft.Extensions.Logging;

namespace RadPlan.Connectors.DicomFolder.Tests;

/// <summary>
/// In-memory <see cref="ILogger{T}"/> that records log entries so tests can assert on sanitized
/// log content (for example that a UID-collision warning was emitted with opaque UIDs/hashes and no
/// PHI). Not a general-purpose provider.
/// </summary>
public sealed class CollectingLogger<T> : ILogger<T>
{
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message)> Entries => _entries;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        _entries.Add((logLevel, formatter(state, exception)));
    }
}

/// <summary>Temp-folder helper that writes fixture bytes to disk and cleans up on dispose.</summary>
public sealed class TempDicomFolder : IDisposable
{
    private readonly string _root;

    public TempDicomFolder()
    {
        _root = Path.Combine(Path.GetTempPath(), "radplan-dicomfolder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public string Write(string relativePath, byte[] bytes)
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, bytes);
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup; test isolation is preserved by the unique root.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }
}
