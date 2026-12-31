using Windows.Media.Core;
using Windows.Media.Playback;

namespace SkeinLink.Platform.Windows.Personal;

public sealed class WindowsCallRingtonePlayer : IDisposable
{
    private readonly object _lock = new();
    private MediaPlayer? _player;
    private string? _activePath;
    private bool _isPlaying;
    private bool _disposed;

    public void Start(string? customPath)
    {
        lock (_lock)
        {
            if (_disposed) return;
            var target = ResolveRingtonePath(customPath);
            if (target is null) return;

            if (_isPlaying && string.Equals(_activePath, target, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            StopLocked();

            try
            {
                var player = new MediaPlayer
                {
                    AudioCategory = MediaPlayerAudioCategory.Communications,
                    IsLoopingEnabled = true,
                    AutoPlay = true,
                    Source = MediaSource.CreateFromUri(new Uri(target))
                };
                player.Play();
                _player = player;
                _activePath = target;
                _isPlaying = true;
            }
            catch
            {
                StopLocked();
            }
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            StopLocked();
        }
    }

    private void StopLocked()
    {
        var player = _player;
        _player = null;
        _activePath = null;
        _isPlaying = false;
        if (player is not null)
        {
            try { player.Pause(); } catch { }
            try { player.Source = null; } catch { }
            try { player.Dispose(); } catch { }
        }
    }

    public static string? ResolveRingtonePath(string? customPath)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
        {
            return customPath;
        }

        string mediaDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");
        string preferred = Path.Combine(mediaDir, "Ring01.wav");
        if (File.Exists(preferred)) return preferred;

        try
        {
            if (Directory.Exists(mediaDir))
            {
                var fallback = Directory.EnumerateFiles(mediaDir, "Ring*.wav").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (fallback is not null) return fallback;
            }
        }
        catch
        {
        }
        return null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            StopLocked();
        }
    }
}
