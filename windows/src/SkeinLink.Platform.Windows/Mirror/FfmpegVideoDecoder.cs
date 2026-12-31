using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SkeinLink.Platform.Windows.Mirror;

public interface IVideoDecoder : IDisposable
{
    bool Hardware { get; }
    string BackendName { get; }
    void Process(byte[] data, long ptsUs, Action<byte[], long, bool> deliver, CancellationToken token);
}

public sealed class VideoDecoderUnavailableException : NotSupportedException
{
    public bool IsHevc { get; }
    public string TechnicalDetails { get; }

    public VideoDecoderUnavailableException(bool isHevc, string technicalDetails, Exception? inner = null)
        : base(isHevc ? "HEVC (H.265) decoder unavailable." : "H.264 decoder unavailable.", inner)
    {
        IsHevc = isHevc;
        TechnicalDetails = technicalDetails;
    }
}

public static class VideoDecoderFactory
{
    public static IVideoDecoder Open(
        int width,
        int height,
        int rate,
        bool hevc,
        bool softwareOnly = false,
        string? ffmpegPath = null,
        Func<bool, IVideoDecoder>? mediaFoundationFactory = null,
        Func<string?, IVideoDecoder?>? ffmpegFactory = null)
    {
        Exception? mfError = null;
        try
        {
            return mediaFoundationFactory != null
                ? mediaFoundationFactory(softwareOnly)
                : VideoTransform.Open(width, height, rate, hevc: hevc, software: softwareOnly);
        }
        catch (Exception ex)
        {
            mfError = ex;
        }

        var fallback = ffmpegFactory != null
            ? ffmpegFactory(ffmpegPath)
            : FfmpegVideoDecoder.TryOpen(width, height, hevc, ffmpegPath);

        if (fallback != null)
            return fallback;

        var details = mfError != null ? $"{mfError.GetType().Name}: {mfError.Message}" : "No MFT found";
        throw new VideoDecoderUnavailableException(hevc, details, mfError);
    }

    public static IVideoDecoder? TryOpenFfmpegFallback(int width, int height, bool hevc, string? ffmpegPath = null)
        => FfmpegVideoDecoder.TryOpen(width, height, hevc, ffmpegPath);
}

public sealed class FfmpegVideoDecoder : IVideoDecoder
{
    private readonly Process _process;
    private readonly Stream _stdin;
    private readonly int _frameBytes;
    private readonly object _deliverGate = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _stdoutTask;
    private readonly Task _stderrTask;
    private readonly StringBuilder _stderrTail = new();
    private readonly Queue<long> _ptsQueue = new();
    private readonly object _ptsGate = new();
    private Action<byte[], long, bool>? _currentDeliver;
    private long _lastPts;
    private volatile Exception? _fatalError;
    private bool _disposed;

    public bool Hardware => false;
    public string BackendName => "FFmpeg (software)";

    public static string? FindExecutable(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return File.Exists(explicitPath) ? explicitPath : null;

        string baseDir = AppContext.BaseDirectory;
        string[] localCandidates =
        [
            Path.Combine(baseDir, "FFmpeg", "ffmpeg.exe"),
            Path.Combine(baseDir, "ffmpeg.exe")
        ];
        foreach (var candidate in localCandidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir, "ffmpeg.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch {  }
            }
        }
        return null;
    }

    public static FfmpegVideoDecoder? TryOpen(int width, int height, bool hevc, string? explicitPath = null, string? customArguments = null)
    {
        string? exe = FindExecutable(explicitPath);
        if (exe == null)
            return null;

        try
        {
            return new FfmpegVideoDecoder(exe, width, height, hevc, customArguments);
        }
        catch
        {
            return null;
        }
    }

    private FfmpegVideoDecoder(string executablePath, int width, int height, bool hevc, string? customArguments)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Video dimensions must be positive and even.");

        _frameBytes = width * height * 3 / 2;
        string codecArg = hevc ? "hevc" : "h264";
        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        if (customArguments != null)
        {
            startInfo.Arguments = customArguments;
        }
        else
        {
            string[] args =
            [
                "-hide_banner", "-loglevel", "error",
                "-fflags", "nobuffer", "-flags", "low_delay",
                "-f", codecArg, "-i", "pipe:0",
                "-f", "rawvideo", "-pix_fmt", "nv12",
                "pipe:1"
            ];
            foreach (var arg in args)
                startInfo.ArgumentList.Add(arg);
        }

        _process = System.Diagnostics.Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start FFmpeg process.");
        _stdin = _process.StandardInput.BaseStream;
        _stdoutTask = Task.Run(() => ReadStdoutLoop(_process.StandardOutput.BaseStream, _cts.Token));
        _stderrTask = Task.Run(() => DrainStderrLoop(_process.StandardError, _cts.Token));
    }

    public void Process(byte[] data, long ptsUs, Action<byte[], long, bool> deliver, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_fatalError is { } err)
            throw new IOException($"FFmpeg decoder failed: {GetStderrSummary()}", err);

        lock (_deliverGate)
            _currentDeliver = deliver;

        lock (_ptsGate)
        {
            if (_ptsQueue.Count >= 120)
                _ptsQueue.Dequeue();
            _ptsQueue.Enqueue(ptsUs);
            _lastPts = ptsUs;
        }

        try
        {
            _stdin.Write(data, 0, data.Length);
            _stdin.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            throw new IOException($"FFmpeg stdin closed: {GetStderrSummary()}", ex);
        }

        token.ThrowIfCancellationRequested();
    }

    private async Task ReadStdoutLoop(Stream stdout, CancellationToken token)
    {
        var buffer = new byte[_frameBytes];
        try
        {
            while (!token.IsCancellationRequested)
            {
                await stdout.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
                long pts;
                lock (_ptsGate)
                    pts = _ptsQueue.Count > 0 ? _ptsQueue.Dequeue() : _lastPts;

                Action<byte[], long, bool>? deliver;
                lock (_deliverGate)
                    deliver = _currentDeliver;

                deliver?.Invoke(buffer, pts, false);
            }
        }
        catch (EndOfStreamException) { }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _fatalError = ex;
        }
    }

    private async Task DrainStderrLoop(StreamReader stderr, CancellationToken token)
    {
        var buf = new char[512];
        try
        {
            while (!token.IsCancellationRequested)
            {
                int read = await stderr.ReadAsync(buf.AsMemory(), token).ConfigureAwait(false);
                if (read <= 0) break;
                lock (_stderrTail)
                {
                    _stderrTail.Append(buf, 0, read);
                    if (_stderrTail.Length > 2048)
                        _stderrTail.Remove(0, _stderrTail.Length - 2048);
                }
            }
        }
        catch {  }
    }

    private string GetStderrSummary()
    {
        lock (_stderrTail)
            return _stderrTail.ToString().Trim();
    }

    public bool HasExited
    {
        get
        {
            try { return _process.HasExited; }
            catch { return true; }
        }
    }

    public int ProcessId => _process.Id;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _stdin.Dispose(); } catch { }
        try
        {
            if (!_process.HasExited && !_process.WaitForExit(300))
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(500);
            }
        }
        catch { }
        try { _process.Dispose(); } catch { }
        try { _cts.Dispose(); } catch { }
    }
}
