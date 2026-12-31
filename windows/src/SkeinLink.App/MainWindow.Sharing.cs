using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using SkeinLink.App.Localization;
using SkeinLink.Platform.Windows.Network;
using SkeinLink.Platform.Windows.Shell;
using Windows.Storage.Streams;

namespace SkeinLink.App;

public sealed partial class MainWindow
{
    internal void ActivateShare(string path)
    {
        ShowAndActivate();
        if (path.Length == 0) return;
        var s = new Strings(_host.Settings.Language);
        var selection = _activeSheet == ActiveSheet.SendFile ? _sendFileSelection : new List<string>();
        if (!_host.IsPaired || !ExplorerShare.AddFile(selection, path))
        {
            ShowToast(s.ExplorerUnavailable);
            return;
        }
        if (_activeSheet != ActiveSheet.SendFile)
        {
            OpenSheet(ActiveSheet.SendFile);
            _sendFileSelection.AddRange(selection);
        }
        Refresh();
    }

    private bool _wifiDialogOpen;

    private async void ShowWifi(Strings s)
    {
        if (_wifiDialogOpen) return;
        _wifiDialogOpen = true;
        var panel = new StackPanel { Spacing = 12, MinWidth = 264 };
        var ring = new ProgressRing { IsActive = true };
        panel.Children.Add(ring);
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme,
            Title = s.ToolWifiShareTitle, Content = panel, CloseButtonText = s.ShareClose
        };
        bool closed = false;
        dialog.Closed += (_, _) => { closed = true; panel.Children.Clear(); };
        try
        {
            SkeinLink.App.Theme.SkeinLinkPalette.ApplyDialog(dialog, RootGrid.ActualTheme);
            var showing = dialog.ShowAsync();
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            try
            {
                var wifi = await Task.Run(WifiShare.Current).WaitAsync(TimeSpan.FromSeconds(10));
                if (closed) return;
                if (wifi.Payload is { } payload)
                {
                    using var generator = new QRCodeGenerator();
                    using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M, forceUtf8: true);
                    using var png = new PngByteQRCode(data);
                    using var stream = new InMemoryRandomAccessStream();
                    using (var writer = new DataWriter(stream))
                    {
                        writer.WriteBytes(png.GetGraphic(8));
                        await writer.StoreAsync();
                        writer.DetachStream();
                    }
                    stream.Seek(0);
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(stream);
                    if (closed) return;
                    panel.Children.Add(new Image { Width = 256, Height = 256, Source = bitmap });
                    label.Text = $"{wifi.Ssid}\n{s.WifiScan}";
                }
                else label.Text = s.WifiFailure(wifi.Error);
            }
            catch (Exception) { label.Text = s.WifiFailure(WifiError.Unavailable); }
            if (closed) return;
            panel.Children.Remove(ring);
            panel.Children.Add(label);
            await showing;
        }
        catch (System.Runtime.InteropServices.COMException) { ShowToast(s.WifiFailure(WifiError.Unavailable)); }
        finally { _wifiDialogOpen = false; }
    }
}
