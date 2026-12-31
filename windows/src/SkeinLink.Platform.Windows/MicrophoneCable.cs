using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SkeinLink.Platform.Windows;

public sealed class MicrophoneCable : IDisposable
{
    private const string Driver = "VB-Audio Virtual Cable";
    private readonly MMDeviceEnumerator _devices = new();
    private readonly BufferedWaveProvider _pcm = new(new WaveFormat(48000, 16, 1))
    {
        BufferDuration = TimeSpan.FromMilliseconds(300)
    };
    private MMDevice? _render;
    private MMDevice? _capture;
    private WasapiOut? _player;
    private volatile bool _stopped;

    public static bool Matches(string driver, string name, bool render) =>
        IsCableDriver(driver) && name == (render ? "CABLE Input" : "CABLE Output") + " (" + driver + ")";

    private static bool IsCableDriver(string driver)
    {
        if (driver == Driver) return true;
        int separator = driver.IndexOf("- ", StringComparison.Ordinal);
        return separator > 0 && driver[..separator].All(char.IsAsciiDigit) &&
            driver[(separator + 2)..] == Driver;
    }

    private MMDevice? Find(DataFlow flow, string? driver = null)
    {
        foreach (var endpoint in _devices.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            if ((driver == null || driver == endpoint.DeviceFriendlyName) && Matches(endpoint.DeviceFriendlyName, endpoint.FriendlyName, flow == DataFlow.Render))
                return endpoint;
            endpoint.Dispose();
        }
        return null;
    }

    public static MicrophoneCable? Open()
    {
        MicrophoneCable? cable = null;
        try
        {
            cable = new();
            cable._render = cable.Find(DataFlow.Render);
            cable._capture = cable.Find(DataFlow.Capture, cable._render?.DeviceFriendlyName);
            if (cable._render != null && cable._capture != null)
            {
                cable._player = new WasapiOut(cable._render, AudioClientShareMode.Shared, true, 30);
                cable._player.Init(cable._pcm);
                cable._player.PlaybackStopped += (_, _) => cable._stopped = true;
                return cable;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
        }
        cable?.Dispose();
        return null;
    }

    public bool Write(ReadOnlyMemory<byte> frame)
    {
        try
        {
            if (_stopped || _render?.State != DeviceState.Active || _capture?.State != DeviceState.Active ||
                _player == null || !MemoryMarshal.TryGetArray(frame, out var pcm) ||
                pcm.Count > _pcm.BufferLength) return false;
            if (pcm.Count > _pcm.BufferLength - _pcm.BufferedBytes) _pcm.ClearBuffer();
            _pcm.AddSamples(pcm.Array!, pcm.Offset, pcm.Count);
            if (_player.PlaybackState == PlaybackState.Stopped) _player.Play();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _pcm.ClearBuffer();
        _player?.Dispose();
        _render?.Dispose();
        _capture?.Dispose();
        _devices.Dispose();
    }
}
