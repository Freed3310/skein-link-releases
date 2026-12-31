using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using SkeinLink.Core.Mirror;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Mirror;
using Windows.Graphics.Capture;
using Windows.Graphics.Imaging;
using WinRT.Interop;

namespace SkeinLink.App.UI.Mirror;

public sealed partial class MirrorWindow
{
    private bool _disconnectedError;

    internal void BeginAndroid(MirrorHeader header)
    {
        if (_shutdown) return;
        _request++;
        _pending = _control = _disconnectedError = false;
        _live = true;
        _start = Environment.TickCount64;
        _selected = Source.Android;
        _width = header.Width;
        _height = header.Height;
        _angle = 0;
        _error = _snapshot = null;
        _bitmap = null;
        _pixels = null;
        Picture.Source = null;
        HideSetup();
        Show();
        Fade(Body);
    }

    private void Present(byte[] pixels)
    {
        if (_width <= 0 || _height <= 0) return;
        if (_bitmap == null || _bitmap.PixelWidth != _width || _bitmap.PixelHeight != _height)
        {
            _bitmap = new WriteableBitmap(_width, _height);
            Picture.Source = _bitmap;
            Placeholder.Visibility = Visibility.Collapsed;
        }
        _pixels = pixels;
        pixels.CopyTo(_bitmap.PixelBuffer);
        _bitmap.Invalidate();
    }

    internal void PresentAndroid(byte[] pixels)
    {
        if (_live && !_shutdown) Present(pixels);
    }

    private void Clear()
    {
        _request++;
        _typing.Stop();
        _typed.Clear();
        _unlockDialog?.Hide();
        _pending = _live = _control = _choosing = _disconnectedError = false;
        _angle = _width = _height = 0;
        _pixels = null;
        _bitmap = null;
        Picture.Source = null;
        CancelPointer();
        Refresh();
    }

    internal void EndAndroid()
    {
        if (_live) Clear();
    }

    internal void Failed(string why)
    {
        _pending = false;
        _disconnectedError = false;
        _error = T("Streaming unavailable", "Трансляция недоступна") + " · " + why;
        Refresh();
    }

    internal void DecoderUnavailable(bool hevc)
    {
        Clear();
        _disconnectedError = false;
        _error = hevc
            ? T("H.265 (HEVC) decoder unavailable. Install HEVC Video Extensions from Microsoft Store or place ffmpeg.exe in the FFmpeg folder.",
                "Не найден декодер H.265 (HEVC). Установите расширение HEVC Video Extensions из Microsoft Store или поместите ffmpeg.exe в папку FFmpeg.")
            : T("H.264 decoder unavailable. Check Windows video codecs or place ffmpeg.exe in the FFmpeg folder.",
                "Не найден декодер H.264. Проверьте системные видеокодеки Windows или поместите ffmpeg.exe в папку FFmpeg.");
        Refresh();
    }

    internal void Disconnected()
    {
        if (Streaming || _choosing || _pending)
        {
            StopPC(false);
            Clear();
            _disconnectedError = true;
            _error = T("Streaming unavailable", "Трансляция недоступна") + " · " + T("Android disconnected", "Android отключён");
            Refresh();
        }
    }

    private async void Start_Click(object sender, RoutedEventArgs args)
    {
        if (Streaming || _choosing || _pending) return;
        if (!_host.HasBulkConnection) { Failed(T("Connect Android over USB or a network", "Подключите Android по USB или сети")); return; }
        _error = _snapshot = null;
        _disconnectedError = false;
        int request = ++_request;
        if (!IsPC)
        {
            _pending = true;
            Refresh();
            await _host.SendMirrorAsync(new Message.MirrorRequest(Guid.NewGuid().ToString()));
            await Task.Delay(TimeSpan.FromSeconds(15));
            if (!_shutdown && request == _request && _pending)
                Failed(T("Start on Android or configure PC start", "Запустите на Android или настройте запуск с PC"));
            return;
        }
        try
        {
            _choosing = true;
            Refresh();
            await _host.SendMirrorAsync(new Message.MirrorState("mac_to_android", "selecting"));
            if (request != _request || _shutdown) return;
            var picker = new GraphicsCapturePicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var item = await picker.PickSingleItemAsync();
            if (request != _request || _shutdown) return;
            if (item == null) { StopPC(); _error = T("Screen selection cancelled", "Выбор экрана отменён"); Refresh(); return; }
            var cast = _cast = new ScreenBroadcast(_host, item);
            cast.Preview += (pixels, w, h) => DispatcherQueue.TryEnqueue(() =>
            {
                if (cast != _cast) return;
                _width = w;
                _height = h;
                Layout();
                Present(pixels);
            });
            cast.Ended += () => DispatcherQueue.TryEnqueue(() => { if (_cast == cast) StopPC(); });
            cast.Failed += ex => DispatcherQueue.TryEnqueue(() => { if (_cast == cast) CaptureFailed(ex); });
            cast.Start();
            _start = Environment.TickCount64;
            _choosing = false;
            Refresh();
        }
        catch (Exception ex) { CaptureFailed(ex); }
    }

    private void CaptureFailed(Exception ex)
    {
        StopPC(false);
        _ = _host.SendMirrorAsync(new Message.MirrorState("mac_to_android", "failed", Error: "capture_failed"));
        Failed(ex.GetType().Name + " " + ex.HResult.ToString("X"));
    }

    internal void StopPC(bool notify = true)
    {
        if (_cast == null && !_choosing) return;
        var old = _cast;
        _cast = null;
        old?.Dispose();
        Clear();
        if (notify) _ = _host.SendMirrorAsync(new Message.MirrorState("mac_to_android", "idle"));
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (IsPC) StopPC();
        else
        {
            _host.StopAndroidMirror();
            _ = _host.SendMirrorAsync(new Message.MirrorState("android_to_mac", "stop_requested"));
            EndAndroid();
        }
    }

    private void Full_Click(object sender, RoutedEventArgs e) =>
        AppWindow.SetPresenter(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen ? AppWindowPresenterKind.Default : AppWindowPresenterKind.FullScreen);

    private void Rotate_Click(object sender, RoutedEventArgs e)
    {
        _angle = (_angle + 90) % 360;
        Layout();
        Fade(Stage);
    }

    private async void Photo_Click(object sender, RoutedEventArgs e)
    {
        if (_pixels == null) { _error = T("No frame yet", "Пока нет изображения"); Refresh(); return; }
        var image = (byte[])_pixels.Clone();
        uint w = (uint)_width, h = (uint)_height;
        string folder = _host.ScreenshotFolder;
        string path = Path.Combine(folder, $"Skein Link {DateTime.Now:yyyy-MM-dd HH.mm.ss.fff}.png");
        try
        {
            if (_host.Settings.ScreenshotFolder == null) Directory.CreateDirectory(folder);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            using var stream = file.AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, image);
            await encoder.FlushAsync();
            _snapshot = path;
            _error = null;
        }
        catch (Exception) { _error = T("Could not save screenshot", "Не удалось сохранить снимок экрана"); }
        Refresh();
    }

    private void Saved_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot != null) _host.RevealLocalFile(_snapshot);
    }

    private async void Quality_Click(object sender, RoutedEventArgs e)
    {
        if (_dialog) return;
        _dialog = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = Theme,
                Title = T("Streaming quality", "Качество трансляции"),
                Content = T("Image quality depends on your internet connection and adjusts automatically.",
                    "Качество изображения зависит от интернет-соединения и подстраивается автоматически."),
                CloseButtonText = "OK"
            };
            SkeinLink.App.Theme.SkeinLinkPalette.ApplyDialog(dialog, Theme);
            await dialog.ShowAsync();
        }
        finally { _dialog = false; }
    }
}
