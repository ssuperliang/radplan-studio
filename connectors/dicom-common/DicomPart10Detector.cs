namespace RadPlan.Connectors.DicomCommon;

/// <summary>
/// Lightweight DICOM Part 10 preamble check. A Part 10 file is 128 zero (or arbitrary) bytes
/// followed by the four-byte magic <c>DICM</c>. Detection here is a fast pre-filter; the actual
/// parse is performed by the DICOM library and any ambiguity is surfaced as a parse diagnostic,
/// never silently accepted.
/// </summary>
public static class DicomPart10Detector
{
    private const int PreambleLength = 128;
    private const int MagicLength = 4;

    private static readonly byte[] Magic = "DICM"u8.ToArray();

    /// <summary>Reads the leading bytes of <paramref name="path"/> and reports Part 10 presence.</summary>
    public static bool IsPart10File(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        Span<byte> header = stackalloc byte[PreambleLength + MagicLength];
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: PreambleLength + MagicLength, useAsync: false);
            var read = stream.Read(header);
            if (read < PreambleLength + MagicLength)
            {
                return false;
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return header.Slice(PreambleLength, MagicLength).SequenceEqual(Magic);
    }
}
