using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using SkeinLink.App.Localization;
using SkeinLink.App.Theme;
using SkeinLink.Transports;
using Windows.Storage.Streams;
using Windows.UI;

namespace SkeinLink.App.UI.Views;

public sealed partial class PairingView : UserControl
{
    private static readonly DateTime AppTimestamp = File.GetLastWriteTimeUtc(typeof(PairingView).Assembly.Location);
    private byte[]? _lastQrBytes;
    private PairingStage? _lastStage;
    private string? _lastSasCode;

    public event Action? RefreshRequested;
    public event Action? ConfirmSasRequested;
    public event Action? RejectSasRequested;
    public event Action? ContinueRequested;

    public PairingView()
    {
        InitializeComponent();
    }

    public void Update(SkeinLinkHost host, Strings s, ElementTheme theme)
    {
        var palette = SkeinLinkPalette.ForTheme(theme);
        var muted = new SolidColorBrush(Color.FromArgb(189, palette.OnSurface.R, palette.OnSurface.G, palette.OnSurface.B));

        var stage = host.CurrentPairingStage;
        StartingPanel.Visibility = stage == PairingStage.Starting ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = stage == PairingStage.Error ? Visibility.Visible : Visibility.Collapsed;
        QrPanel.Visibility = stage == PairingStage.Qr ? Visibility.Visible : Visibility.Collapsed;
        SasPanel.Visibility = stage == PairingStage.ConfirmSas ? Visibility.Visible : Visibility.Collapsed;
        AwaitingPanel.Visibility = stage == PairingStage.AwaitingActivation ? Visibility.Visible : Visibility.Collapsed;
        SuccessPanel.Visibility = stage == PairingStage.Success ? Visibility.Visible : Visibility.Collapsed;

        ErrorPanel.Background = palette.SurfaceFillBrush;
        ErrorPanel.BorderBrush = palette.SurfaceStrokeBrush;
        StartingText.Text = s.StartingServer;
        StartingText.Foreground = muted;
        ErrorTitleText.Text = s.ServerErrorTitle;
        ErrorTitleText.Foreground = palette.DangerInkBrush;
        ErrorDetailText.Text = host.StartupError ?? host.LastError ?? string.Empty;
        ErrorDetailText.Foreground = muted;

        QrTitleText.Text = s.PairingTitle;
        QrTitleText.Foreground = palette.OnSurfaceBrush;
        bool clockBehind = DateTime.UtcNow.AddMinutes(5) < AppTimestamp;
        QrSubtitleText.Text = clockBehind ? s.ClockWarning : s.PairingSubtitle;
        QrSubtitleText.Foreground = clockBehind ? palette.DangerInkBrush : muted;
        RefreshLabel.Text = s.RefreshQr;
        ClockLink.Content = s.ClockSettings;
        ClockLink.Visibility = clockBehind || _showClockHelp ? Visibility.Visible : Visibility.Collapsed;

        if (stage == PairingStage.Qr && host.PairingQrCborBytes is { Length: > 0 } qrBytes)
        {
            if (_lastQrBytes is null || !_lastQrBytes.AsSpan().SequenceEqual(qrBytes))
            {
                _lastQrBytes = (byte[])qrBytes.Clone();
                _ = RenderQrAsync(qrBytes);
            }
        }

        SasPhoneIcon.StrokeBrush = palette.OnSurfaceBrush;
        SasTitleText.Text = s.SasTitle;
        SasTitleText.Foreground = palette.OnSurfaceBrush;
        SasSubtitleText.Text = s.SasSubtitle;
        SasSubtitleText.Foreground = muted;
        BuildSasTiles(host.SasCode ?? string.Empty, palette);

        SasRejectButton.Background = palette.SurfaceFillBrush;
        SasRejectButton.BorderBrush = palette.SurfaceStrokeBrush;
        SasRejectButton.Content = s.SasMismatch;
        SasRejectButton.Foreground = palette.DangerInkBrush;

        SasConfirmButton.Background = palette.PrimaryActionFillBrush;
        SasConfirmButton.Content = s.SasMatch;
        SasConfirmButton.Foreground = palette.PrimaryActionLabelBrush;

        AwaitingLinkIcon.StrokeBrush = palette.OnSurfaceBrush;
        AwaitingTitleText.Text = s.AwaitingTitle;
        AwaitingTitleText.Foreground = palette.OnSurfaceBrush;
        AwaitingSubtitleText.Text = s.AwaitingSubtitle;
        AwaitingSubtitleText.Foreground = muted;
        CancelAwaitingButton.Background = palette.SurfaceFillBrush;
        CancelAwaitingButton.BorderBrush = palette.SurfaceStrokeBrush;
        CancelAwaitingButton.Content = s.CancelPairing;
        CancelAwaitingButton.Foreground = palette.OnSurfaceBrush;

        SuccessFill.Fill = new SolidColorBrush(Color.FromArgb(31, 0x5E, 0xEA, 0xD4));
        SuccessStroke.Stroke = palette.BrandAccentBrush;
        SuccessCheckIcon.StrokeBrush = palette.BrandAccentBrush;
        SuccessTitleText.Text = s.SuccessTitle;
        SuccessTitleText.Foreground = palette.OnSurfaceBrush;
        SuccessSubtitleText.Text = s.SuccessSubtitle;
        SuccessSubtitleText.Foreground = muted;
        ContinueButton.Background = palette.PrimaryActionFillBrush;
        ContinueButton.Content = s.Done;
        ContinueButton.Foreground = palette.PrimaryActionLabelBrush;

        if (_lastStage != stage)
        {
            _lastStage = stage;
            if (stage == PairingStage.Success) MotionHelper.AttachScaleIn(SuccessBadge, 0.9);
            else MotionHelper.AttachPageEntrance(ContentHost);
        }
    }

    private void BuildSasTiles(string code, SkeinLinkColorSet palette)
    {
        if (_lastSasCode == code && SasTilesGrid.Children.Count > 0)
        {
            foreach (Border b in SasTilesGrid.Children)
            {
                b.Background = palette.SurfaceFillBrush;
                b.BorderBrush = palette.SurfaceStrokeBrush;
                if (b.Child is TextBlock tb) tb.Foreground = palette.OnSurfaceBrush;
            }
            return;
        }
        _lastSasCode = code;
        SasTilesGrid.Children.Clear();
        SasTilesGrid.ColumnDefinitions.Clear();

        for (int i = 0; i < code.Length; i++)
        {
            SasTilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tb = new TextBlock
            {
                Text = code[i].ToString(),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 24,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = palette.OnSurfaceBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var tile = new Border
            {
                CornerRadius = new CornerRadius(12),
                MinHeight = 54,
                Background = palette.SurfaceFillBrush,
                BorderBrush = palette.SurfaceStrokeBrush,
                BorderThickness = new Thickness(1),
                Child = tb
            };
            Grid.SetColumn(tile, i);
            SasTilesGrid.Children.Add(tile);
        }
    }

    private async Task RenderQrAsync(byte[] payload)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data);
        double scale = XamlRoot?.RasterizationScale ?? 1;
        int modules = data.ModuleMatrix.Count;
        int pixels = Math.Max(1, (int)Math.Round(320 * scale / modules));
        byte[] bytes = png.GetGraphic(pixels);
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        if (_lastQrBytes is null || !_lastQrBytes.AsSpan().SequenceEqual(payload)) return;
        QrImage.Width = QrImage.Height = modules * pixels / scale;
        QrImage.Source = bitmap;
    }

    private bool _showClockHelp;

    private void Refresh_Click(object sender, RoutedEventArgs args)
    {
        _showClockHelp = true;
        RefreshRequested?.Invoke();
    }
    private void SasConfirmButton_Click(object sender, RoutedEventArgs e) => ConfirmSasRequested?.Invoke();
    private void SasRejectButton_Click(object sender, RoutedEventArgs e) => RejectSasRequested?.Invoke();
    private void ContinueButton_Click(object sender, RoutedEventArgs e) => ContinueRequested?.Invoke();
}
