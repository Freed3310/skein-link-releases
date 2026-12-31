using SkeinLink.Core.Control;
using SkeinLink.Core.Notifications;
using SkeinLink.Core.Protocol;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage2BCoreTests : IDisposable
{
    private readonly string _tempDir;

    public Stage2BCoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "skeinlink-2b-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Theory]
    [InlineData("russian", SkeinLink.Core.Settings.AppLanguage.Ru)]
    [InlineData("english", SkeinLink.Core.Settings.AppLanguage.En)]
    [InlineData(null, SkeinLink.Core.Settings.AppLanguage.En)]
    public void InstallerLanguageSeedsOnlyNewSettings(string? language, SkeinLink.Core.Settings.AppLanguage expected)
    {
        var store = new SkeinLink.Core.Settings.AppSettingsStore(_tempDir);
        var settings = store.Load(language);
        Assert.Equal(expected, settings.Language);
        Assert.False(settings.FollowSystemLanguage);
        store.Save(settings);
        Assert.Equal(expected, store.Load(language == "russian" ? "english" : "russian").Language);
    }

    [Theory]
    [InlineData("ru-RU", SkeinLink.Core.Settings.AppLanguage.Ru)]
    [InlineData("en-US", SkeinLink.Core.Settings.AppLanguage.En)]
    [InlineData("de-DE", SkeinLink.Core.Settings.AppLanguage.En)]
    public void AppearancePreservesExplicitLanguageAndTrayPreference(string culture, SkeinLink.Core.Settings.AppLanguage expected)
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(culture);
            var store = new SkeinLink.Core.Settings.AppSettingsStore(_tempDir);
            File.WriteAllText(Path.Combine(_tempDir, "settings.json"), "{\"Language\":\"Ru\"}");
            var settings = store.Load();
            Assert.True(settings.ShowTrayIcon);
            Assert.False(settings.FollowSystemLanguage);
            Assert.Equal(SkeinLink.Core.Settings.AppLanguage.Ru, settings.Language);
            settings.ShowTrayIcon = false;
            settings.FollowSystemLanguage = true;
            store.Save(settings);
            settings = store.Load();
            Assert.True(settings.FollowSystemLanguage);
            Assert.False(settings.ShowTrayIcon);
            Assert.Equal(expected, settings.Language);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void DesktopMatchesPreferKnownIdsAndRequireWholeNames()
    {
        var apps = new DesktopApps([
            new("Telegram Desktop", "Telegram", true),
            new("Café Chat", "Other", false),
            new("Калькулятор", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", true)]);
        Assert.True(apps.Match("org.telegram.messenger", "Café Chat")!.Running);
        Assert.True(apps.Match("com.google.android.calculator", "Calculator")!.Running);
        Assert.False(apps.Match("com.other", "CAFE-chat")!.Running);
        Assert.Null(apps.Match("com.other", "Chat"));
        Assert.Null(apps.Match("com.other", "!!!"));
    }

    [Fact]
    public void DedupPersistsOnlyLocalExceptions()
    {
        var store = new SkeinLink.Core.Settings.AppSettingsStore(_tempDir);
        var settings = store.Load();
        Assert.Empty(settings.NotificationDedupExceptions);
        settings.NotificationDedupExceptions = ["com.chat"];
        store.Save(settings);
        var saved = store.Load();
        Assert.Equal("com.chat", Assert.Single(saved.NotificationDedupExceptions));
        Assert.Empty(saved.DisabledNotificationAppIds);
    }

    [Fact]
    public void NotificationMirrorStoreAssemblesOutOfOrderPagesAndCachesIcons()
    {
        var store = new NotificationMirrorStore(_tempDir, ["com.muted.app"]);
        byte[] pngA = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01];
        byte[] pngB = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x02];

        Assert.False(store.ApplyCatalogPage("cat-1", "Pixel 11 Pro", 1, 2,
            [new NotificationAppInfo("com.zeta", "Zeta", pngB)]));
        Assert.Empty(store.GetApps());

        Assert.False(store.ApplyCatalogPage("cat-2", "Pixel 11 Pro", 1, 2,
            [new NotificationAppInfo("com.beta", "Beta", pngB)]));
        Assert.False(store.ApplyCatalogPage("cat-2", "Pixel 11 Pro", 0, 2,
            [new NotificationAppInfo("com.zeta", "Zeta", pngB)]) == false);
        var apps = store.GetApps();
        Assert.Equal(2, apps.Count);
        Assert.Equal("Beta", apps[0].AppName);
        Assert.Equal("Zeta", apps[1].AppName);

        var iconPath = store.GetIconFilePath("com.beta");
        Assert.NotNull(iconPath);
        Assert.True(File.Exists(iconPath));
        Assert.Equal(pngB, File.ReadAllBytes(iconPath));
        Assert.Equal(iconPath, store.GetIconFilePath("com.zeta"));

        Assert.False(store.IsEnabled("com.muted.app"));
        Assert.True(store.IsEnabled("com.beta"));
        Assert.True(store.SetEnabled("com.beta", false));
        Assert.False(store.IsEnabled("com.beta"));
        Assert.Single(store.Search("zet"));

        var reloaded = new NotificationMirrorStore(_tempDir, store.GetDisabledAppIds());
        Assert.Equal(2, reloaded.GetApps().Count);
        Assert.Equal(iconPath, reloaded.GetIconFilePath("com.beta"));
        Assert.False(reloaded.IsEnabled("com.beta"));

        reloaded.ReplaceCatalog([new NotificationAppInfo("com.alpha", "Alpha", pngA)]);
        Assert.Null(reloaded.GetIconFilePath("com.beta"));
        Assert.False(File.Exists(iconPath));
        Assert.NotNull(reloaded.GetIconFilePath("com.alpha"));
    }

    [Fact]
    public void NotificationActionFlagsAddsCloseOnlyWhenCannotMarkRead()
    {
        int withMarkRead = NotificationActionFlags.Compute(canReply: true, canMarkRead: true, canArchive: false, canOpenOnPhone: true);
        Assert.True((withMarkRead & NotificationActionFlags.Reply) != 0);
        Assert.True((withMarkRead & NotificationActionFlags.MarkRead) != 0);
        Assert.True((withMarkRead & NotificationActionFlags.OpenOnPhone) != 0);
        Assert.True((withMarkRead & NotificationActionFlags.Close) == 0);

        int withoutMarkRead = NotificationActionFlags.Compute(canReply: false, canMarkRead: false, canArchive: true, canOpenOnPhone: false);
        Assert.True((withoutMarkRead & NotificationActionFlags.Archive) != 0);
        Assert.True((withoutMarkRead & NotificationActionFlags.Close) != 0);
    }

    [Fact]
    public void RemoteScanCoordinatorValidatesCardPanLinksExpiryAndErrors()
    {
        var coord = new RemoteScanCoordinator();
        long now = 1_700_000_000_000;

        var req = coord.CreateRequest(now, "req-1");
        Assert.True(coord.IsPending);
        Assert.Equal("code", req.Mode);

        var (ignored, _, _) = coord.AcceptResult("other", "url", "QR_CODE", "https://example.com", null, now + 100);
        Assert.False(ignored);
        Assert.True(coord.IsPending);

        var (handled, card, err) = coord.AcceptResult("req-1", "url", "QR_CODE", "https://example.com/a", null, now + 1_000);
        Assert.True(handled);
        Assert.Equal(RemoteScanErrorKind.None, err);
        Assert.NotNull(card);
        Assert.True(card!.IsWebLink);
        Assert.False(coord.IsPending);

        coord.CreateRequest(now, "req-2");
        var (_, panCard, panErr) = coord.AcceptResult("req-2", "card_pan", "NFC", "4111222233334444", null, now + 100);
        Assert.Equal(RemoteScanErrorKind.None, panErr);
        Assert.NotNull(panCard);
        Assert.False(panCard!.IsWebLink);
        Assert.Equal("••••••••••••4444", panCard.MaskedCardNumber);

        coord.CreateRequest(now, "req-3");
        var (badHandled, badCard, badErr) = coord.AcceptResult("req-3", "card_pan", "NFC", "4111-abcd", null, now + 100);
        Assert.True(badHandled);
        Assert.Null(badCard);
        Assert.Equal(RemoteScanErrorKind.InvalidResult, badErr);

        coord.CreateRequest(now, "req-4");
        var (lateHandled, _, _) = coord.AcceptResult("req-4", "text", "QR_CODE", "abc", null, now + RemoteScanCoordinator.DefaultTimeoutMs + 1);
        Assert.False(lateHandled);

        var (errHandled, _, mappedErr) = coord.AcceptResult("req-4", "", "", "", "card_number_unavailable", now + 100);
        Assert.True(errHandled);
        Assert.Equal(RemoteScanErrorKind.CardNumberUnavailable, mappedErr);
    }

    [Fact]
    public void MusicStateDataCalculatesElapsedAndValueEquality()
    {
        var t0 = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000);
        var state = new MusicStateData(
            "s1", "pkg", "App", "Track", "Artist",
            IsPlaying: true, CanPlayPause: true, CanSkipPrevious: true, CanSkipNext: true,
            CanLike: false, CanDislike: false, IsLiked: false, IsDisliked: false,
            CanSeekTo: true, CanSetVolume: true, VolumeLevel: 5, VolumeMin: 0, VolumeMax: 15,
            PositionMs: 10_000, DurationMs: 30_000, ArtworkJpeg: [1, 2, 3]);

        Assert.Equal(15_000, state.ElapsedMs(t0, t0.AddSeconds(5)));
        Assert.Equal(30_000, state.ElapsedMs(t0, t0.AddSeconds(50)));
        Assert.Equal(10_000, (state with { IsPlaying = false }).ElapsedMs(t0, t0.AddSeconds(5)));
        Assert.Equal(state, state with { ArtworkJpeg = [1, 2, 3] });
        Assert.NotEqual(state, state with { ArtworkJpeg = [1, 2, 4] });
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
