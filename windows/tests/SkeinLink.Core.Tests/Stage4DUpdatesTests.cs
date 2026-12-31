using SkeinLink.Core.Updates;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage4DUpdatesTests
{
    [Fact]
    public void RateLimitIsDistinctFromForbiddenAndRespectsServerHeaders()
    {
        Assert.Equal(AppUpdateStatus.Unavailable, GitHubReleases.EvaluateResponse(403, "Forbidden", "0.2.0").Status);
        Assert.Equal(AppUpdateStatus.RateLimited,
            GitHubReleases.EvaluateResponse(403, "secondary rate limit", "0.2.0").Status);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var primary = GitHubReleases.EvaluateResponse(403, "", "0.2.0", remaining: "0", reset: (now + 180).ToString());
        Assert.Equal(now + 180, primary.RetryAt);
        Assert.True(GitHubReleases.EvaluateResponse(403, "", "0.2.0", retryAfter: "120").RetryAt >= now + 120);
    }

    [Fact]
    public void BackgroundLimitIsSilentAndManualCheckReusesIt()
    {
        int calls = 0;
        var store = new AppUpdateStore(_ =>
        {
            calls++;
            return Task.FromResult(GitHubReleases.EvaluateResponse(429, "", "0.2.0"));
        });
        store.CheckOnLaunch();
        Assert.Null(store.Notice);
        store.CheckManually();
        Assert.Equal(AppUpdateStatus.RateLimited, store.Notice?.Status);
        Assert.Equal(1, calls);
        Assert.False(store.CheckingManually);
    }

    [Fact]
    public void ExpiredLimitAllowsRecheckAndPreservesTheLastRelease()
    {
        var release = new AppRelease("v0.3.0", "0.3.0", GitHubReleases.ReleasesPageUrl);
        var results = new Queue<AppUpdateResult>(new[]
        {
            AppUpdateResult.Available(release),
            new AppUpdateResult(AppUpdateStatus.RateLimited, RetryAt: 1),
            AppUpdateResult.UpToDate
        });
        var store = new AppUpdateStore(_ => Task.FromResult(results.Dequeue()));
        store.CheckOnLaunch();
        store.DismissNotice();
        store.CheckManually();
        Assert.Equal(release, store.Available);
        Assert.Equal(AppUpdateStatus.RateLimited, store.Notice?.Status);
        store.DismissNotice();
        store.CheckManually();
        Assert.Equal(AppUpdateStatus.UpToDate, store.Notice?.Status);
        Assert.Null(store.Available);
    }

    private const string WinAssetReleaseJson = """
        {
          "tag_name": "v0.10.0",
          "html_url": "https://github.com/Freed3310/skein-link-releases/releases/tag/v0.10.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "Skein-Link-Android.apk",
              "state": "uploaded",
              "browser_download_url": "https://github.com/Freed3310/skein-link-releases/releases/download/v0.10.0/Skein-Link-Android.apk"
            },
            {
              "name": "Skein-Link-Windows-arm64.exe",
              "state": "uploaded",
              "browser_download_url": "https://github.com/Freed3310/skein-link-releases/releases/download/v0.10.0/Skein-Link-Windows-arm64.exe"
            },
            {
              "name": "Skein-Link-Windows-x64.exe",
              "state": "uploaded",
              "browser_download_url": "https://github.com/Freed3310/skein-link-releases/releases/download/v0.10.0/Skein-Link-Windows-x64.exe"
            }
          ]
        }
        """;

    private const string RealV010NoWindowsJson = """
        {
          "tag_name": "v0.1.0",
          "html_url": "https://github.com/Freed3310/skein-link-releases/releases/tag/v0.1.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "Skein-Link-Android.apk",
              "state": "uploaded",
              "browser_download_url": "https://github.com/Freed3310/skein-link-releases/releases/download/v0.1.0/Skein-Link-Android.apk"
            },
            {
              "name": "Skein-Link-Relay.zip",
              "state": "uploaded",
              "browser_download_url": "https://github.com/Freed3310/skein-link-releases/releases/download/v0.1.0/Skein-Link-Relay.zip"
            },
            {
              "name": "Skein.Link.dmg",
              "state": "uploaded",
              "browser_download_url": "https://github.com/Freed3310/skein-link-releases/releases/download/v0.1.0/Skein.Link.dmg"
            }
          ]
        }
        """;

    [Fact]
    public void ComparesVersionsNumericallyAndSelectsWindowsX64Exe()
    {
        var available = GitHubReleases.EvaluateResponse(200, WinAssetReleaseJson, "0.9.9");
        Assert.Equal(AppUpdateStatus.Available, available.Status);
        Assert.Equal("0.10.0", available.Release?.Version);
        Assert.Equal("Skein-Link-Windows-x64.exe", available.Release?.WindowsAssetName);
        Assert.Equal(
            "https://github.com/Freed3310/skein-link-releases/releases/download/v0.10.0/Skein-Link-Windows-x64.exe",
            available.Release?.PreferredUrl.AbsoluteUri);

        Assert.Equal(AppUpdateStatus.UpToDate, GitHubReleases.EvaluateResponse(200, WinAssetReleaseJson, "0.10.0").Status);
        Assert.Equal(AppUpdateStatus.UpToDate, GitHubReleases.EvaluateResponse(200, WinAssetReleaseJson, "0.10.1").Status);
        Assert.Equal(
            AppUpdateStatus.UpToDate,
            GitHubReleases.EvaluateResponse(200, WinAssetReleaseJson.Replace("\"v0.10.0\"", "\"v0.10.0+build.3\""), "0.10.0").Status);
    }

    [Fact]
    public void MissingWindowsAssetAndUntrustedUrlsAreHandled()
    {
        var noWin = GitHubReleases.EvaluateResponse(200, RealV010NoWindowsJson, "0.1.0");
        Assert.Equal(AppUpdateStatus.NoWindowsAsset, noWin.Status);
        Assert.Equal("0.1.0", noWin.Release?.Version);

        var untrustedHost = WinAssetReleaseJson.Replace(
            "https://github.com/Freed3310/skein-link-releases/releases/download/v0.10.0/Skein-Link-Windows-x64.exe",
            "https://evil.example.com/Skein-Link-Windows-x64.exe");
        Assert.Equal(AppUpdateStatus.NoWindowsAsset, GitHubReleases.EvaluateResponse(200, untrustedHost, "0.1.0").Status);

        var nonHttps = WinAssetReleaseJson.Replace(
            "https://github.com/Freed3310/skein-link-releases/releases/download/v0.10.0/Skein-Link-Windows-x64.exe",
            "http://github.com/Freed3310/skein-link-releases/releases/download/v0.10.0/Skein-Link-Windows-x64.exe");
        Assert.Equal(AppUpdateStatus.NoWindowsAsset, GitHubReleases.EvaluateResponse(200, nonHttps, "0.1.0").Status);
    }

    [Fact]
    public void UnpublishedAndInvalidResponsesAreDistinct()
    {
        Assert.Equal(AppUpdateStatus.NoPublishedRelease, GitHubReleases.EvaluateResponse(404, "", "0.1.0").Status);
        Assert.Equal(AppUpdateStatus.NoPublishedRelease, GitHubReleases.EvaluateResponse(200, """{"tag_name":"v1.0.0","draft":true}""", "0.1.0").Status);
        Assert.Equal(AppUpdateStatus.NoPublishedRelease, GitHubReleases.EvaluateResponse(200, """{"tag_name":"v1.0.0","prerelease":true}""", "0.1.0").Status);
        Assert.Equal(AppUpdateStatus.RateLimited, GitHubReleases.EvaluateResponse(429, "", "0.1.0").Status);
        Assert.Equal(AppUpdateStatus.Unavailable, GitHubReleases.EvaluateResponse(500, "", "0.1.0").Status);
        Assert.Equal(AppUpdateStatus.Unavailable, GitHubReleases.EvaluateResponse(200, "{broken", "0.1.0").Status);
        Assert.Equal(AppUpdateStatus.Unavailable, GitHubReleases.EvaluateResponse(200, """{"tag_name":"not-semver"}""", "0.1.0").Status);
    }

    [Fact]
    public async Task StoreJoinsManualCheckWithStartupAndKeepsBannerOnDismiss()
    {
        int calls = 0;
        var release = new AppRelease("v0.2.0", "0.2.0", new Uri("https://github.com/Freed3310/skein-link-releases/releases/tag/v0.2.0"));
        var gate = new TaskCompletionSource<AppUpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new AppUpdateStore(_ =>
        {
            Interlocked.Increment(ref calls);
            return gate.Task;
        });

        var noticed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.StateChanged += () => { if (store.Notice is not null) noticed.TrySetResult(true); };

        store.CheckOnLaunch();
        store.CheckOnLaunch();
        store.CheckManually();
        gate.SetResult(AppUpdateResult.Available(release));
        await noticed.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(1, calls);
        Assert.Equal(AppUpdateStatus.Available, store.Notice?.Status);
        Assert.False(store.CheckingManually);
        store.DismissNotice();
        Assert.Null(store.Notice);
        Assert.Equal(release, store.Available);
    }

    [Fact]
    public async Task StoreUnavailableDoesNotClearKnownAvailableRelease()
    {
        var release = new AppRelease("v0.2.0", "0.2.0", new Uri("https://github.com/Freed3310/skein-link-releases/releases/tag/v0.2.0"));
        bool fail = false;
        var store = new AppUpdateStore(_ => Task.FromResult(fail ? AppUpdateResult.Unavailable : AppUpdateResult.Available(release)));
        var tcs1 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.StateChanged += () => { if (store.Available is not null) tcs1.TrySetResult(true); };
        store.CheckOnLaunch();
        await tcs1.Task.WaitAsync(TimeSpan.FromSeconds(3));
        store.DismissNotice();

        fail = true;
        var tcs2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.StateChanged += () => { if (store.Notice?.Status == AppUpdateStatus.Unavailable) tcs2.TrySetResult(true); };
        store.CheckManually();
        await tcs2.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(release, store.Available);
        Assert.Equal(AppUpdateStatus.Unavailable, store.Notice?.Status);
    }
}
