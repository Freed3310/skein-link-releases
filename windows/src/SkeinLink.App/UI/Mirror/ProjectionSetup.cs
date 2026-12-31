using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace SkeinLink.App.UI.Mirror;

public sealed partial class MirrorWindow
{
    private bool _busy;
    private void Setup_Click(object sender,RoutedEventArgs e)
    {
        Overlay.Visibility = Visibility.Visible;
        Page.IsHitTestVisible = false;
        Fade(Overlay);
    }
    private void CloseSetup(object sender,RoutedEventArgs e) => HideSetup();
    private void DismissSetup(object sender,TappedRoutedEventArgs e) => HideSetup();
    private void PanelTapped(object sender,TappedRoutedEventArgs e) => e.Handled = true;
    private void HideSetup()
    {
        Overlay.Visibility = Visibility.Collapsed;
        Page.IsHitTestVisible = true;
        Code.Password = "";
    }
    private void Wifi_Click(object sender,RoutedEventArgs e)
    {
        Pair.Visibility = V(Pair.Visibility != Visibility.Visible);
        Refresh();
        Fade(Pair);
    }
    private static bool ValidEndpoint(string s) => IPEndPoint.TryParse(s,out var ep) && ep.Port > 0;
    private void ValidatePair(object sender,RoutedEventArgs e)
    {
        if (PairButton != null) PairButton.IsEnabled = !_busy && ValidEndpoint(Endpoint.Text) && Regex.IsMatch(Code.Password, "^[0-9]{6}$");
    }
    private static async Task<string> Adb(params string[] args)
    {
        var start = new ProcessStartInfo(SkeinLink.Transports.Usb.AdbInstallation.Find() ?? throw new IOException())
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        start.ArgumentList.Add("-P");
        start.ArgumentList.Add("15037");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); throw; }
        await errors;
        if (process.ExitCode != 0) throw new IOException();
        return await output;
    }
    private async void Configure_Click(object sender,RoutedEventArgs e)
    {
        if (_busy) return;
        SetupState.Visibility = Visibility.Visible;
        string? Fingerprint() => _host.PairedAndroidFingerprintHex?.Replace(":","").ToLowerInvariant();
        var expected = Fingerprint();
        if (expected?.Length != 64) { SetupState.Text = T("Link Android first","Сначала подключите Android"); return; }
        if (SkeinLink.Transports.Usb.AdbInstallation.Find() is null)
        {
            Code.Password = "";
            SetupState.Text = T("Install Android SDK Platform-Tools and set SKEINLINK_ADB to the full path of adb.exe.",
                "Установите Android SDK Platform-Tools и укажите полный путь к adb.exe в SKEINLINK_ADB.");
            return;
        }
        _busy = true;
        Configure.IsEnabled = PairButton.IsEnabled = false;
        SetupState.Text = T("Checking Android…","Проверяем подключение Android…");
        try
        {
            await Adb("start-server");
            if (ReferenceEquals(sender,PairButton))
            {
                string address = Endpoint.Text;
                if (!ValidEndpoint(address) || !Regex.IsMatch(Code.Password,"^[0-9]{6}$")) throw new IOException();
                await Adb("pair",address,Code.Password);
                Code.Password = "";
                await Task.Delay(1000);
                foreach (string line in (await Adb("mdns","services")).Split('\n'))
                {
                    var fields = Regex.Split(line.Trim(),@"\s+");
                    if (fields.Length >= 3 && fields[1].TrimEnd('.') == "_adb-tls-connect._tcp" && ValidEndpoint(fields[^1])
                        && IPEndPoint.Parse(address).Address.Equals(IPEndPoint.Parse(fields[^1]).Address))
                        await Adb("connect",fields[^1]);
                }
            }
            for (int attempt=0;attempt<7;attempt++)
            {
                string devices = await Adb("devices");
                foreach (Match m in Regex.Matches(devices,@"(?m)^(\S+)\s+device\s*$"))
                {
                    string serial = m.Groups[1].Value;
                    string probe = await Adb("-s",serial,"shell","am","broadcast","--receiver-foreground","-a",
                        "com.skeinlink.app.action.CHECK_PROJECTION_SETUP","-n","com.skeinlink.app/.ProjectionSetupReceiver");
                    if (!probe.Contains("Broadcast completed: result=-1, data=\"" + expected + "\"",StringComparison.Ordinal)) continue;
                    if (Fingerprint() != expected || _shutdown) throw new IOException();
                    await Adb("-s",serial,"shell","cmd","appops","set","com.skeinlink.app","PROJECT_MEDIA","allow");
                    string result = await Adb("-s",serial,"shell","cmd","appops","get","com.skeinlink.app","PROJECT_MEDIA");
                    if (!Regex.IsMatch(result,@"PROJECT_MEDIA: allow(;|\s*$)")) throw new IOException();
                    SetupState.Text = T("Setup complete. Debugging can now be turned off.","Готово. Теперь отладку можно отключить.");
                    return;
                }
                if (devices.Contains("unauthorized")) break;
                await Task.Delay(500);
            }
            SetupState.Text = T("Connect the linked Android and authorize this PC.","Подключите сопряжённый Android и разрешите подключение к PC.");
        }
        catch (Exception) { SetupState.Text = T("Check Android connection and try again.","Проверьте подключение Android и повторите попытку."); }
        finally
        {
            try { await Adb("kill-server"); }
            catch (Exception) { SetupState.Text = T("Could not close setup connection.","Не удалось закрыть подключение для настройки."); }
            Code.Password = "";
            _busy = false;
            Configure.IsEnabled = true;
            ValidatePair(sender,e);
        }
    }
}
