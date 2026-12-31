using System.Buffers.Binary;
using System.Text;

namespace SkeinLink.Core.Usb;

public static class AoaProtocol
{
    public const ushort Vendor = 0x18D1, Accessory = 0x2D00, AccessoryAdb = 0x2D01;
    public const byte GetProtocol = 51, SendString = 52, Start = 53;
    public const byte In = 0xC0, Out = 0x40;
    public static IReadOnlyList<string> Strings { get; } = Array.AsReadOnly(new[]
    {
        "Skein Link", "Skein Link Android", "Skein Link cable transport",
        "1.0", "https://skeinlink.local", "0000000000000001"
    });
    public static bool IsAccessory(int vid, int pid) => vid == Vendor && pid is Accessory or AccessoryAdb;
    public static byte[] Payload(int index) => Encoding.UTF8.GetBytes(Strings[index] + "\0");
    public static bool Supported(ReadOnlySpan<byte> version) =>
        version.Length >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(version) >= 1;
}
