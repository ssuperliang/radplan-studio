using System.Text;

namespace RadPlan.Connectors.DicomFolder;

/// <summary>
/// Process-wide DICOM library bootstrap for the folder connector. fo-dicom requires a registered
/// <see cref="CodePagesEncodingProvider"/> to decode non-ASCII DICOM text (ISO 2022 single-byte
/// character sets). Registration is idempotent and cheap.
/// </summary>
public static class FolderConnectorBootstrap
{
    private static readonly object Gate = new();
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        lock (Gate)
        {
            if (_initialized)
            {
                return;
            }

            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _initialized = true;
        }
    }
}
