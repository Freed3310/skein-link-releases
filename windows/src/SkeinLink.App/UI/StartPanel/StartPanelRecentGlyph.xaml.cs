using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SkeinLink.App.Theme;
using SkeinLink.App.UI.Controls;
using SkeinLink.Core.StartPanel;
using SkeinLink.Transports;

namespace SkeinLink.App.UI.StartPanel;

public sealed partial class StartPanelRecentGlyph : UserControl
{
    public StartPanelRecentGlyph()
    {
        InitializeComponent();
    }

    private (StartPanelRecentKind, string, string?, string?, bool)? _current;

    public void Configure(StartPanelRecentItem item, SkeinLinkHost host, bool dark)
    {
        var key = (item.Kind, item.SourceId, item.FileLocalPath, item.FileMimeType, dark);
        if (_current == key) return;
        _current = key;
        PreviewHost.Children.Clear();
        ClipboardBadge.Visibility = item.Kind == StartPanelRecentKind.CopiedText ? Visibility.Visible : Visibility.Collapsed;
        var palette = SkeinLinkPalette.ForTheme(dark ? ElementTheme.Dark : ElementTheme.Light);
        if (item.Kind == StartPanelRecentKind.ReceivedFile)
            PreviewHost.Children.Add(LocalPreview.ForFile(item.FileLocalPath, item.FileMimeType, palette, 34));
        else if (item.Kind == StartPanelRecentKind.CopiedImage &&
            host.ClipboardHistory.Entries.FirstOrDefault(e => e.EventId == item.SourceId && e.IsImage) is { } entry)
            PreviewHost.Children.Add(LocalPreview.ForClipboard(host.ClipboardHistory, entry, palette, 34));
    }
}
