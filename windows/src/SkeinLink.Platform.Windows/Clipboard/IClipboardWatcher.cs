using SkeinLink.Core.Clipboard;

namespace SkeinLink.Platform.Windows.Clipboard;

public interface IClipboardWatcher : IDisposable
{
    event Action<ClipboardContent>? LocalChangeDetected;
    bool IsFocusPaused { get; set; }
    void Start();
    void Stop();
    void ApplyRemoteText(string text);
    void ApplyRemoteImage(byte[] data, string mimeType);
    void CopyToClipboard(ClipboardContent content);
    bool TryCopyToClipboard(ClipboardContent content)
    {
        CopyToClipboard(content);
        return true;
    }
    bool CopySensitiveText(string text);
    ClipboardContent? ReadCurrentContent();
}
