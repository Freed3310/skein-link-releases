using SkeinLink.Platform.Windows.Network;
using SkeinLink.Platform.Windows.Shell;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage4CSharingIntegrationTests
{
    private static WifiShare Profile(string auth, string encrypted = "false") => WifiShare.FromProfile($"""
        <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
          <name>profile</name><SSIDConfig><SSID><name>Тест;A</name></SSID><nonBroadcast>true</nonBroadcast></SSIDConfig>
          <MSM><security><authEncryption><authentication>{auth}</authentication><encryption>none</encryption></authEncryption>
            <sharedKey><protected>{encrypted}</protected><keyMaterial>a:b,c\d;&amp;</keyMaterial></sharedKey>
          </security></MSM>
        </WLANProfile>
        """);

    [Fact]
    public void WifiQrEscapesAndRejectsProtectedOrEnterpriseKeys()
    {
        Assert.Equal(@"WIFI:T:WPA;S:Тест\;A;P:a\:b\,c\\d\;&;H:true;;", Profile("WPA2PSK").Payload);
        Assert.Equal(@"WIFI:T:nopass;S:Тест\;A;H:true;;", Profile("open").Payload);
        Assert.StartsWith("WIFI:T:SAE;", Profile("WPA3SAE").Payload);
        Assert.Null(Profile("WPA2PSK", "true").Payload);
        Assert.Equal(WifiError.AccessDenied, Profile("WPA2PSK", "true").Error);
        Assert.Equal(WifiError.Unsupported, Profile("WPA2").Error);
    }

    [Fact]
    public async Task ExplorerForwardsUnicodePathOnceWithoutSendingFileBytes()
    {
        var key = Guid.NewGuid().ToString();
        var file = Path.Combine(Path.GetTempPath(), $"тест 4C & {key}.txt");
        await File.WriteAllTextAsync(file, "fixture");
        try
        {
            using var primary = new ShareActivation(key);
            using var secondary = new ShareActivation(key);
            Assert.True(primary.IsPrimary);
            Assert.False(secondary.IsPrimary);
            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var listen = primary.ListenAsync(path => received.TrySetResult(path));
            await secondary.ForwardAsync(file);
            var selection = new List<string>();
            Assert.True(ExplorerShare.AddFile(selection, await received.Task.WaitAsync(TimeSpan.FromSeconds(5))));
            Assert.True(ExplorerShare.AddFile(selection, file));
            Assert.False(ExplorerShare.AddFile(selection, Path.GetTempPath()));
            Assert.False(ExplorerShare.AddFile(selection, @"\\host\share\file.txt"));
            Assert.False(ExplorerShare.AddFile(selection, file + ":stream"));
            Assert.Equal(file, Assert.Single(selection));
            primary.Dispose();
            await listen.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { File.Delete(file); }
    }
}
