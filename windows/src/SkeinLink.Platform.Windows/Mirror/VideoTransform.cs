using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;
using static Vortice.MediaFoundation.MediaFactory;
using Keys = Vortice.MediaFoundation.MediaTypeAttributeKeys;

namespace SkeinLink.Platform.Windows.Mirror;

public sealed class VideoTransform : IVideoDecoder
{
    private static readonly Lazy<bool> Startup = new(() => { MFStartup(false).CheckError(); return true; });
    private static readonly Guid CodecApiLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid CodecApiForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    private static readonly Guid IidCodecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    private readonly IMFTransform _codec;
    private readonly IMFMediaEventGenerator? _events;
    private readonly ID3D11Device? _device;
    private readonly IMFDXGIDeviceManager? _manager;
    private readonly bool _encode;
    private readonly int _rate;
    private int _requests;
    private readonly int _width, _height;
    private readonly bool _hevc;
    private readonly bool _hardware;
    private IMFMediaBuffer? _inputBuffer;
    private int _inputBufferCapacity;
    private IMFMediaBuffer? _outputTargetBuffer;
    private int _outputTargetCapacity;
    private byte[] _outputBytes = [];
    private int _outputStride;
    private int _outputRows;

    public bool Hardware => _hardware;
    public string BackendName { get; }

    public static VideoTransform Open(int width, int height, int rate, int bitrate = 0, bool hevc = false, bool software = false)
    {
        _ = Startup.Value;
        var encode = bitrate > 0;
        var format = hevc ? VideoFormatGuids.Hevc : VideoFormatGuids.H264;
        var compressed = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = format };
        var raw = new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.NV12 };
        Exception? error = null;
        bool[] order = software ? [false] : (!encode && !hevc) ? [false, true] : [true, false];
        foreach (bool hardware in order)
        {
            uint flags = 0x40u | (hardware && encode ? 4u : 1u);
            using var candidates = MFTEnumEx(
                encode ? TransformCategoryGuids.VideoEncoder : TransformCategoryGuids.VideoDecoder,
                flags,
                encode ? raw : compressed,
                encode ? compressed : raw);
            foreach (var candidate in candidates)
            {
                try
                {
                    return new VideoTransform(candidate, width, height, rate, bitrate, format, hevc, hardware);
                }
                catch (Exception ex) { error = ex; }
            }
        }
        throw new NotSupportedException("No compatible video transform", error);
    }

    private VideoTransform(IMFActivate factory, int width, int height, int rate, int bitrate, Guid format, bool hevc, bool hardware)
    {
        _encode = bitrate > 0;
        _width = width;
        _height = height;
        _rate = rate;
        _hevc = hevc;
        _hardware = hardware;
        string friendly = hevc ? "HEVC MFT" : "H264 MFT";
        try { friendly = factory.GetString(TransformAttributeKeys.MftFriendlyNameAttribute); } catch { }
        BackendName = hardware ? $"{friendly} (DXVA/HW)" : $"{friendly} (SW)";

        _codec = factory.ActivateObject<IMFTransform>();
        try
        {
            using var attributes = _codec.Attributes;
            if (hardware && _encode)
            {
                attributes.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u).CheckError();
                _events = _codec.QueryInterface<IMFMediaEventGenerator>();
            }
            if (hardware && !_encode)
            {
                _device = D3D11.D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.VideoSupport | DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_0 });
                using var thread = _device.QueryInterface<ID3D11Multithread>();
                thread.SetMultithreadProtected(true);
                _manager = MFCreateDXGIDeviceManager();
                _manager.ResetDevice(_device).CheckError();
                _codec.ProcessMessage(TMessageType.MessageSetD3DManager, (nuint)_manager.NativePointer);
            }
            attributes?.Set(SinkWriterAttributeKeys.LowLatency, 1u);
            if (_encode)
                TrySetCodecApiUInt32(CodecApiLowLatencyMode, 1u);
            using var compressed = MakeType(format);
            if (_encode)
            {
                compressed.Set(Keys.AvgBitrate, (uint)bitrate).CheckError();
                if (!hevc)
                    compressed.Set(Keys.Mpeg2Profile, 66u).CheckError();
                _codec.SetOutputType(0, compressed, 0);
                using var input = MakeType(VideoFormatGuids.NV12);
                _codec.SetInputType(0, input, 0);
            }
            else
            {
                _codec.SetInputType(0, compressed, 0);
                SelectOutput();
            }
            _codec.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
            _codec.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
        }
        catch { Dispose(); throw; }
    }

    private IMFMediaType MakeType(Guid subtype)
    {
        var t = MFCreateMediaType();
        t.Set(Keys.MajorType, MediaTypeGuids.Video).CheckError();
        t.Set(Keys.Subtype, subtype).CheckError();
        t.Set(Keys.FrameSize, ((ulong)_width << 32) | (uint)_height).CheckError();
        t.Set(Keys.FrameRate, ((ulong)_rate << 32) | 1).CheckError();
        t.Set(Keys.InterlaceMode, 2u).CheckError();
        return t;
    }

    private void SelectOutput()
    {
        for (int i = 0; i < 32; i++)
        {
            using var type = _codec.GetOutputAvailableType(0, i);
            if (type.GetGUID(Keys.Subtype) != VideoFormatGuids.NV12) continue;
            _codec.SetOutputType(0, type, 0);
            CaptureOutputLayout(type);
            return;
        }
        throw new NotSupportedException("NV12");
    }

    private void CaptureOutputLayout(IMFMediaType type)
    {
        int stride = _width;
        int rows = _height;
        try
        {
            int s = (int)type.GetUInt32(Keys.DefaultStride);
            if (s > 0 && s >= _width) stride = s;
        }
        catch { }
        try
        {
            ulong fs = type.GetUInt64(Keys.FrameSize);
            int h = (int)(fs & 0xFFFFFFFF);
            if (h >= _height) rows = h;
        }
        catch { }
        _outputStride = stride;
        _outputRows = rows;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetCodecValue(IntPtr self, ref Guid key, [MarshalAs(UnmanagedType.Struct)] ref object value);

    private bool TrySetCodecApiUInt32(Guid key, uint val)
    {
        Guid api = IidCodecApi;
        if (Marshal.QueryInterface(_codec.NativePointer, ref api, out var ptr) < 0) return false;
        try
        {
            var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(ptr), 9 * IntPtr.Size);
            var set = Marshal.GetDelegateForFunctionPointer<SetCodecValue>(method);
            object value = val;
            return set(ptr, ref key, ref value) == 0;
        }
        catch { return false; }
        finally { Marshal.Release(ptr); }
    }

    public bool RequestKeyFrame() => _encode && TrySetCodecApiUInt32(CodecApiForceKeyFrame, 1u);

    private IMFMediaBuffer GetOrCreateInputBuffer(int requiredLength)
    {
        if (_inputBuffer == null || _inputBufferCapacity < requiredLength)
        {
            _inputBuffer?.Dispose();
            int cap = Math.Max(requiredLength, 64 * 1024);
            _inputBuffer = MFCreateMemoryBuffer(cap);
            _inputBufferCapacity = cap;
        }
        return _inputBuffer;
    }

    private IMFMediaBuffer GetOrCreateOutputBuffer(int requiredLength)
    {
        if (_outputTargetBuffer == null || _outputTargetCapacity < requiredLength)
        {
            _outputTargetBuffer?.Dispose();
            _outputTargetBuffer = MFCreateMemoryBuffer(requiredLength);
            _outputTargetCapacity = requiredLength;
        }
        return _outputTargetBuffer;
    }

    public void Process(byte[] data, long ptsUs, Action<byte[], long, bool> deliver, CancellationToken token)
    {
        if (_events != null)
        {
            var deadline = Environment.TickCount64 + 2000;
            while (_requests == 0)
            {
                token.ThrowIfCancellationRequested();
                if (Environment.TickCount64 > deadline) throw new TimeoutException("Video encoder");
                IMFMediaEvent evt;
                try { evt = _events.GetEvent(1); }
                catch (Exception e) when (e.HResult == unchecked((int)0xC00D3E80)) { Thread.Sleep(1); continue; }
                using (evt)
                {
                    evt.Status.CheckError();
                    if (evt.EventType == MediaEventTypes.TransformNeedInput) _requests++;
                    if (evt.EventType == MediaEventTypes.TransformHaveOutput) Read(deliver);
                }
            }
            _requests--;
        }
        using var sample = MFCreateSample();
        var buffer = GetOrCreateInputBuffer(data.Length);
        buffer.Lock(out var address, out _, out _);
        try { Marshal.Copy(data, 0, address, data.Length); }
        finally { buffer.Unlock(); }
        buffer.CurrentLength = data.Length;
        sample.AddBuffer(buffer);
        sample.SampleTime = ptsUs * 10;
        sample.SampleDuration = 10_000_000 / _rate;
        _codec.ProcessInput(0, sample, 0);
        if (_events == null) while (Read(deliver)) token.ThrowIfCancellationRequested();
    }

    private bool Read(Action<byte[], long, bool> deliver)
    {
        var info = _codec.GetOutputStreamInfo(0);
        bool mftProvides = (info.Flags & 0x100) != 0;
        var target = !mftProvides ? MFCreateSample() : null;
        if (target != null)
        {
            int required = Math.Max(info.Size, _width * _height * 2);
            var outBuf = GetOrCreateOutputBuffer(required);
            outBuf.CurrentLength = 0;
            target.AddBuffer(outBuf);
        }
        using var targetScope = target;
        var packet = new OutputDataBuffer { Sample = target };
        var result = _codec.ProcessOutput(0, 1, ref packet, out _);
        packet.Events?.Dispose();
        using var supplied = target == null ? packet.Sample : null;
        if (result.Code == unchecked((int)0xC00D6D72)) return false; // NEED_MORE_INPUT
        if (!_encode && result.Code == unchecked((int)0xC00D6D61)) { SelectOutput(); return true; }
        result.CheckError();
        var sample = target ?? supplied;
        if (sample == null) return false;
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out var address, out _, out var length);
        try
        {
            if (length <= 0 || length > 128 * 1024 * 1024) throw new InvalidDataException("Video buffer");
            if (_encode)
            {
                var copy = new byte[length];
                Marshal.Copy(address, copy, 0, length);
                sample.GetUInt32(SampleAttributeKeys.CleanPoint, out uint keyEnc);
                deliver(copy, sample.SampleTime / 10, keyEnc != 0);
                return true;
            }

            int copyLen = length;
            if (_outputStride > _width && _outputRows >= _height && _outputStride * _outputRows * 3 / 2 <= length)
                copyLen = _outputStride * _outputRows * 3 / 2;
            else if (length == _width * _height * 2 && _outputStride == _width && _outputRows == _height)
                copyLen = _width * _height * 3 / 2;

            if (_outputBytes.Length != copyLen)
                _outputBytes = new byte[copyLen];
            Marshal.Copy(address, _outputBytes, 0, copyLen);
        }
        finally { buffer.Unlock(); }
        sample.GetUInt32(SampleAttributeKeys.CleanPoint, out uint key);
        deliver(_outputBytes, sample.SampleTime / 10, key != 0);
        return true;
    }

    public void Dispose()
    {
        _inputBuffer?.Dispose();
        _inputBuffer = null;
        _outputTargetBuffer?.Dispose();
        _outputTargetBuffer = null;
        _events?.Dispose();
        _codec.Dispose();
        _manager?.Dispose();
        _device?.Dispose();
    }
}
