using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Focus;
using SkeinLink.Core.Security;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage2ACoreTests
{
    [Fact]
    public void ClipboardHistoryDeduplicatesPinsTrimsAndCleansOrphans()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"skeinlink-clip-{Guid.NewGuid():N}");
        try
        {
            var store = new ClipboardHistoryStore(dir, initialLimit: 10);
            store.RecordText("alpha", "e1", 1000, ClipboardHistorySource.Local);
            store.RecordText("beta", "e2", 2000, ClipboardHistorySource.Remote);
            store.RecordText("alpha", "e3", 3000, ClipboardHistorySource.Remote);

            Assert.Equal(2, store.Entries.Count);
            Assert.Equal("e1", store.Entries[0].EventId); // Original identity kept, promoted to top
            Assert.Equal(ClipboardHistorySource.Remote, store.Entries[0].Source);

            store.TogglePin("e2");
            Assert.Equal("e2", store.Entries[0].EventId);
            Assert.True(store.Entries[0].IsPinned);

            byte[] img = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
            store.RecordImage(img, "image/png", "img1", 4000, ClipboardHistorySource.Remote);
            var imgEntry = store.Entries.First(e => e.IsImage);
            Assert.Equal(img, store.LoadImageBytes(imgEntry));

            var imgDir = Path.Combine(dir, "clipboard-images");
            Assert.Single(Directory.GetFiles(imgDir));

            bool keptPins = store.Clear();
            Assert.True(keptPins);
            Assert.Single(store.Entries);
            Assert.Equal("e2", store.Entries[0].EventId);
            Assert.Empty(Directory.GetFiles(imgDir));

            for (int i = 0; i < 15; i++)
            {
                store.RecordText($"item-{i}", $"id-{i}", 5000 + i, ClipboardHistorySource.Local);
            }
            Assert.Equal(10, store.Entries.Count);
            Assert.Contains(store.Entries, e => e.EventId == "e2");

            var reloaded = new ClipboardHistoryStore(dir);
            Assert.Equal(10, reloaded.Limit);
            Assert.Equal(10, reloaded.Entries.Count);
            Assert.True(reloaded.Entries[0].IsPinned);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ClipboardClassifierDetectsKinds()
    {
        Assert.Equal(ClipboardContentKind.Image, ClipboardContentClassifier.Classify("", isImage: true, isOneTimeCode: false));
        Assert.Equal(ClipboardContentKind.VerificationCode, ClipboardContentClassifier.Classify("123456", isImage: false, isOneTimeCode: true));
        Assert.Equal(ClipboardContentKind.Link, ClipboardContentClassifier.Classify("https://example.com/a?b=1", false, false));
        Assert.Equal(ClipboardContentKind.Email, ClipboardContentClassifier.Classify("user@example.com", false, false));
        Assert.Equal(ClipboardContentKind.Code, ClipboardContentClassifier.Classify("{\"ok\": true}", false, false));
        Assert.Equal(ClipboardContentKind.Text, ClipboardContentClassifier.Classify("Привет мир", false, false));
    }

    [Fact]
    public void FocusModeGatesEventsAndExpiresByClock()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"skeinlink-focus-{Guid.NewGuid():N}");
        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        try
        {
            using var focus = new FocusModeStore(dir, () => now, enableTimer: false);
            Assert.False(focus.IsActive);
            Assert.True(focus.AllowsClipboardSnapshot);
            Assert.True(focus.AcceptsRemoteEvent(now.ToUnixTimeMilliseconds()));

            focus.Start(FocusDuration.FifteenMinutes);
            Assert.True(focus.IsActive);
            Assert.False(focus.AllowsClipboardSnapshot);
            Assert.False(focus.AcceptsRemoteEvent(now.ToUnixTimeMilliseconds() + 1000));
            Assert.Equal("15:00", focus.RemainingText);

            ulong staleToken = focus.Generation;
            now = now.AddMinutes(16);
            focus.Refresh();
            Assert.False(focus.IsActive);
            Assert.False(focus.AcceptsLocalChange(staleToken));
            Assert.False(focus.AcceptsRemoteEvent(now.AddMinutes(-2).ToUnixTimeMilliseconds()));
            Assert.True(focus.AcceptsRemoteEvent(now.ToUnixTimeMilliseconds()));
            Assert.False(focus.AllowsClipboardSnapshot);
            Assert.True(focus.AcceptsLocalChange(focus.Generation));
            Assert.True(focus.AllowsClipboardSnapshot);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void OneTimeCodeGateValidatesFreshnessFormatAndDedup()
    {
        var gate = new OneTimeCodeEventGate();
        long now = 1_700_000_000_000;

        Assert.True(gate.Accept("123456", "req-1", now - 5_000, now + 60_000, now));
        Assert.False(gate.Accept("123456", "req-1", now - 5_000, now + 60_000, now));
        Assert.False(gate.Accept("ABCD", "req-2", now, now + 60_000, now));
        Assert.False(gate.Accept("123", "req-3", now, now + 60_000, now));
        Assert.False(gate.Accept("123456", "req-4", now - 400_000, now + 60_000, now)); // TTL too long
        Assert.False(gate.Accept("123456", "req-5", now - 60_000, now - 40_000, now));
        Assert.True(gate.Accept("AB12CD", "req-6", now, now + 120_000, now));
    }

    [Fact]
    public void LinkHandoffValidatorAndGateEnforceSafety()
    {
        Assert.True(LinkHandoffValidator.TryNormalizeUrl("https://example.com/path?q=1", out var norm));
        Assert.Equal("https://example.com/path?q=1", norm);
        Assert.False(LinkHandoffValidator.TryNormalizeUrl("javascript:alert(1)", out _));
        Assert.False(LinkHandoffValidator.TryNormalizeUrl("file:///C:/Windows/System32", out _));
        Assert.False(LinkHandoffValidator.TryNormalizeUrl("https://user:pass@example.com/", out _));
        Assert.False(LinkHandoffValidator.TryNormalizeUrl("https://example.com/" + new string('a', 4100), out _));

        var gate = new LinkHandoffGate();
        long now = 1_700_000_000_000;
        Assert.True(gate.Accept("l1", "https://example.com", now - 5_000, now, out var opened));
        Assert.Equal("https://example.com/", opened);
        Assert.False(gate.Accept("l1", "https://example.com", now - 5_000, now, out _));
        Assert.False(gate.Accept("l2", "https://example.com", now - 130_000, now, out _));
        Assert.False(gate.Accept("l3", "ftp://example.com", now, now, out _));
    }
}
