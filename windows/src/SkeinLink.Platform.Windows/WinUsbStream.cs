using Microsoft.Win32.SafeHandles;
using SkeinLink.Core.Crypto;
using SkeinLink.Core.Usb;
using System.Runtime.InteropServices;

namespace SkeinLink.Platform.Windows;

public sealed class WinUsbStream : IByteStream, IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private record struct Setup(byte Type, byte Request, ushort Value, ushort Index, ushort Length);
    [StructLayout(LayoutKind.Sequential)]
    private struct Pipe { public int Type; public byte Id; public ushort Packet; public byte Interval; }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, int share, nint security, int mode, int flags, nint template);
    [DllImport("winusb")] private static extern bool WinUsb_Initialize(SafeFileHandle file, out nint handle);
    [DllImport("winusb")] private static extern bool WinUsb_Free(nint handle);
    [DllImport("winusb")] private static extern bool WinUsb_ControlTransfer(nint h, Setup setup, [In, Out] byte[] bytes, int length, out int moved, nint ov);
    [DllImport("winusb")] private static extern bool WinUsb_QueryPipe(nint h, byte alt, byte index, out Pipe pipe);
    [DllImport("winusb")] private static extern bool WinUsb_SetPipePolicy(nint h, byte id, int policy, int size, ref int value);
    [DllImport("winusb", SetLastError = true)] private static extern bool WinUsb_ReadPipe(nint h, byte id, [Out] byte[] bytes, int length, out int moved, nint ov);
    [DllImport("winusb")] private static extern bool WinUsb_WritePipe(nint h, byte id, byte[] bytes, int length, out int moved, nint ov);
    [DllImport("winusb")] private static extern bool WinUsb_AbortPipe(nint h, byte id);

    private readonly SafeFileHandle _file;
    private readonly nint _handle;
    private byte _input, _output;
    private readonly byte[] _buffer = new byte[16384];
    private int _offset, _end;
    private volatile bool _aborted;

    public WinUsbStream(string path)
    {
        _file = CreateFileW(path, 0xC0000000, 3, 0, 3, 0x40000000, 0);
        if (_file.IsInvalid || !WinUsb_Initialize(_file, out _handle))
        {
            _file.Dispose();
            throw new IOException("WinUSB interface unavailable.");
        }
    }

    private bool Control(byte type, byte request, ushort index, byte[] bytes) =>
        WinUsb_ControlTransfer(_handle, new(type, request, 0, index, (ushort)bytes.Length),
            bytes, bytes.Length, out int moved, 0) && moved == bytes.Length;

    public bool StartAccessory()
    {
        var version = new byte[2];
        if (!Control(AoaProtocol.In, AoaProtocol.GetProtocol, 0, version) || !AoaProtocol.Supported(version)) return false;
        for (ushort i = 0; i < AoaProtocol.Strings.Count; i++)
            if (!Control(AoaProtocol.Out, AoaProtocol.SendString, i, AoaProtocol.Payload(i))) return false;
        return Control(AoaProtocol.Out, AoaProtocol.Start, 0, []);
    }

    public void OpenBulk()
    {
        for (byte i = 0; i < 32 && WinUsb_QueryPipe(_handle, 0, i, out var pipe); i++)
        {
            if (pipe.Type != 2) continue;
            if ((pipe.Id & 128) != 0) _input = pipe.Id;
            else _output = pipe.Id;
            int timeout = 4000;
            if (!WinUsb_SetPipePolicy(_handle, pipe.Id, 3, sizeof(int), ref timeout))
                throw new IOException("WinUSB timeout policy failed.");
        }
        if (_input == 0 || _output == 0) throw new IOException("Missing accessory bulk endpoints.");
    }

    private Func<bool>? _isStandby;

    public void BeginSession(Func<bool> isStandby)
    {
        int timeout = 16000;
        if (!WinUsb_SetPipePolicy(_handle, _input, 3, sizeof(int), ref timeout) ||
            !WinUsb_SetPipePolicy(_handle, _output, 3, sizeof(int), ref timeout))
            throw new IOException("WinUSB session timeout policy failed.");
        _isStandby = isStandby;
    }

    public byte[] ReadExactly(int count)
    {
        var result = new byte[count];
        for (int position = 0; position < count;)
        {
            if (_aborted) throw new IOException("USB stopped.");
            if (_offset == _end)
            {
                _offset = 0;
                if (!WinUsb_ReadPipe(_handle, _input, _buffer, _buffer.Length, out _end, 0))
                {
                    int error = Marshal.GetLastWin32Error();
                    _end = 0;
                    const int ErrorSemTimeout = 121;
                    if (error == ErrorSemTimeout && position == 0)
                    {
                        if (_isStandby == null) throw new TimeoutException("AOA handshake timed out.");
                        if (count == sizeof(int) && _isStandby()) continue;
                    }
                    throw new IOException($"USB read failed ({error}).");
                }
                if (_end == 0) continue;
            }
            int size = Math.Min(count - position, _end - _offset);
            Buffer.BlockCopy(_buffer, _offset, result, position, size);
            _offset += size;
            position += size;
        }
        return result;
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty)
        {
            var packet = data[..Math.Min(data.Length, 16384)].ToArray();
            if (_aborted || !WinUsb_WritePipe(_handle, _output, packet, packet.Length, out int moved, 0) || moved != packet.Length)
                throw new IOException("USB write failed.");
            data = data[moved..];
        }
    }

    public void Abort()
    {
        _aborted = true;
        WinUsb_AbortPipe(_handle, _input);
        WinUsb_AbortPipe(_handle, _output);
    }

    public void Dispose()
    {
        WinUsb_Free(_handle);
        _file.Dispose();
    }
}
