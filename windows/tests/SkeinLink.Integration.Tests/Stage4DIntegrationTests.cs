using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32;
using SkeinLink.Core.Updates;
using SkeinLink.Platform.Windows;
using SkeinLink.Platform.Windows.Shell;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage4DIntegrationTests
{
    private sealed class LoopbackHttpFixture : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _serverTask;

        public Uri BaseUri { get; }

        public LoopbackHttpFixture(Func<Task<(int Status, string Body, TimeSpan Delay)>> responder)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUri = new Uri($"http://127.0.0.1:{port}/releases/latest");
            _serverTask = Task.Run(async () =>
            {
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                        _ = Task.Run(async () =>
                        {
                            using (client)
                            {
                                var stream = client.GetStream();
                                var buf = new byte[4096];
                                _ = await stream.ReadAsync(buf, _cts.Token);
                                var (status, body, delay) = await responder();
                                if (delay > TimeSpan.Zero) await Task.Delay(delay, _cts.Token);
                                var payload = Encoding.UTF8.GetBytes(body);
                                var header = $"HTTP/1.1 {status} Test\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                                var headerBytes = Encoding.ASCII.GetBytes(header);
                                await stream.WriteAsync(headerBytes, _cts.Token);
                                await stream.WriteAsync(payload, _cts.Token);
                            }
                        });
                    }
                }
                catch { }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _serverTask.Wait(1000); } catch { }
            _cts.Dispose();
        }
    }

    [Fact]
    public async Task LocalHttpFixtureCoversAllUpdateStates()
    {
        int mode = 0;
        using var fixture = new LoopbackHttpFixture(() => mode switch
        {
            0 => Task.FromResult((200, """{"tag_name":"v0.2.0","assets":[{"name":"Skein-Link-Windows-x64.exe","state":"uploaded","browser_download_url":"http://127.0.0.1/dl.exe"}]}""", TimeSpan.Zero)),
            1 => Task.FromResult((200, """{"tag_name":"v0.1.0","assets":[{"name":"Skein-Link-Windows-x64.exe","state":"uploaded","browser_download_url":"http://127.0.0.1/dl.exe"}]}""", TimeSpan.Zero)),
            2 => Task.FromResult((200, """{"tag_name":"v0.0.9","assets":[{"name":"Skein-Link-Windows-x64.exe","state":"uploaded","browser_download_url":"http://127.0.0.1/dl.exe"}]}""", TimeSpan.Zero)),
            3 => Task.FromResult((200, """{"tag_name":"v0.2.0","assets":[{"name":"Skein.Link.dmg","state":"uploaded","browser_download_url":"http://127.0.0.1/app.dmg"}]}""", TimeSpan.Zero)),
            4 => Task.FromResult((200, "not-json{", TimeSpan.Zero)),
            _ => Task.FromResult((200, "{}", TimeSpan.FromSeconds(2)))
        });

        mode = 0;
        Assert.Equal(AppUpdateStatus.Available, (await GitHubReleases.CheckAsync("0.1.0", endpoint: fixture.BaseUri)).Status);
        mode = 1;
        Assert.Equal(AppUpdateStatus.UpToDate, (await GitHubReleases.CheckAsync("0.1.0", endpoint: fixture.BaseUri)).Status);
        mode = 2;
        Assert.Equal(AppUpdateStatus.UpToDate, (await GitHubReleases.CheckAsync("0.1.0", endpoint: fixture.BaseUri)).Status);
        mode = 3;
        Assert.Equal(AppUpdateStatus.NoWindowsAsset, (await GitHubReleases.CheckAsync("0.1.0", endpoint: fixture.BaseUri)).Status);
        mode = 4;
        Assert.Equal(AppUpdateStatus.Unavailable, (await GitHubReleases.CheckAsync("0.1.0", endpoint: fixture.BaseUri)).Status);
        mode = 5;
        Assert.Equal(AppUpdateStatus.Unavailable, (await GitHubReleases.CheckAsync("0.1.0", endpoint: fixture.BaseUri, timeout: TimeSpan.FromMilliseconds(200))).Status);

        using var temp = new TcpListener(IPAddress.Loopback, 0);
        temp.Start();
        int closedPort = ((IPEndPoint)temp.LocalEndpoint).Port;
        temp.Stop();
        var offline = await GitHubReleases.CheckAsync("0.1.0", endpoint: new Uri($"http://127.0.0.1:{closedPort}/latest"), timeout: TimeSpan.FromSeconds(2));
        Assert.Equal(AppUpdateStatus.Unavailable, offline.Status);
    }

    [Fact]
    public void LaunchAtLoginHandlesSpacesStartupApprovedAndUpgradePath()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var runKey = $@"Software\SkeinLinkTests\{suffix}\Run";
        var approvedKey = $@"Software\SkeinLinkTests\{suffix}\Approved";
        var exeV1 = @"C:\Program Files\Skein Link\SkeinLink.App.exe";
        var exeV2 = @"D:\Apps\Skein Link New\SkeinLink.App.exe";

        try
        {
            Assert.Equal(LaunchAtLoginStatus.Disabled, LaunchAtLogin.GetState(runKey, approvedKey, exeV1).Status);

            var enabled = LaunchAtLogin.SetEnabled(true, runKey, approvedKey, exeV1);
            Assert.Equal(LaunchAtLoginStatus.Enabled, enabled.Status);
            Assert.Equal($"\"{exeV1}\" --autostart", enabled.RegisteredCommand);
            Assert.Equal(exeV1, LaunchAtLogin.TryParseExecutablePath(enabled.RegisteredCommand));

            using (var ak = Registry.CurrentUser.CreateSubKey(approvedKey))
                ak.SetValue(LaunchAtLogin.ValueName, new byte[] { 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            Assert.Equal(LaunchAtLoginStatus.DisabledByWindows, LaunchAtLogin.GetState(runKey, approvedKey, exeV1).Status);

            Assert.Equal(LaunchAtLoginStatus.Enabled, LaunchAtLogin.SetEnabled(true, runKey, approvedKey, exeV1).Status);

            Assert.True(LaunchAtLogin.UpdatePathIfEnabled(exeV2, runKey));
            Assert.Equal(LaunchAtLoginStatus.PointsToOtherLocation, LaunchAtLogin.GetState(runKey, approvedKey, exeV1).Status);
            Assert.Equal(LaunchAtLoginStatus.Enabled, LaunchAtLogin.GetState(runKey, approvedKey, exeV2).Status);

            Assert.True(LaunchAtLogin.RemoveIfOwned(null, runKey));
            Assert.Equal(LaunchAtLoginStatus.Disabled, LaunchAtLogin.GetState(runKey, approvedKey, exeV2).Status);
            Assert.False(LaunchAtLogin.UpdatePathIfEnabled(exeV2, runKey));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\SkeinLinkTests\{suffix}", throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void ExplorerShareUpdatesPathAndCleansOwnedEntry()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var subKey = $@"Software\SkeinLinkTests\{suffix}\SkeinLink.Send";
        var exeV1 = @"C:\Program Files\Skein Link\SkeinLink.App.exe";
        var exeV2 = @"D:\Skein Link v2\SkeinLink.App.exe";

        try
        {
            ExplorerShare.SetEnabled(true, "Отправить через Skein Link", subKey, exeV1);
            Assert.True(ExplorerShare.IsEnabled(subKey, exeV1));
            Assert.True(ExplorerShare.UpdateInstalledPath(exeV2, subKey));
            Assert.False(ExplorerShare.IsEnabled(subKey, exeV1));
            Assert.True(ExplorerShare.IsEnabled(subKey, exeV2));
            Assert.Equal("Отправить через Skein Link", Registry.GetValue($@"HKEY_CURRENT_USER\{subKey}", "", null) as string);
            Assert.True(ExplorerShare.RemoveIfOwned(subKey));
            Assert.False(ExplorerShare.HasRegisteredCommand(subKey));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\SkeinLinkTests\{suffix}", throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public async Task ShareActivationDeliversQuitToken()
    {
        var id = $"SLW.Quit.{Guid.NewGuid():N}";
        using var primary = new ShareActivation(id);
        using var secondary = new ShareActivation(id);
        Assert.True(primary.IsPrimary);
        Assert.False(secondary.IsPrimary);
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listen = primary.ListenAsync(msg => tcs.TrySetResult(msg));
        await secondary.RequestQuitAsync();
        Assert.Equal(ShareActivation.QuitToken, await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        primary.Dispose();
        await listen.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void UsbDeviceAndHelperInfoClassifyAccessoryModes()
    {
        var d2d00 = new UsbDevice(@"USB\VID_18D1&PID_2D00\67020DLKX00B8A", true, [], null);
        Assert.True(d2d00.NeedsAccessoryDriver);
        Assert.True(d2d00.ExcludesAdb);

        var d2d01 = new UsbDevice(@"USB\VID_18D1&PID_2D01&MI_00\7&2FE8026&0&0000", true, [], null);
        Assert.True(d2d01.NeedsAccessoryDriver);
        Assert.False(d2d01.ExcludesAdb);

        Assert.Equal("67020DLKX00B8A", AoaHelperInfo.TryExtractPixelSerial(@"USB\VID_18D1&PID_4EE1\67020DLKX00B8A"));
        Assert.Equal("67020DLKX00B8A", AoaHelperInfo.TryExtractPixelSerial(@"USB\VID_18D1&PID_2D00\67020DLKX00B8A"));
        Assert.Null(AoaHelperInfo.TryExtractPixelSerial(@"USB\VID_1234&PID_5678\ABC123"));
    }
}
