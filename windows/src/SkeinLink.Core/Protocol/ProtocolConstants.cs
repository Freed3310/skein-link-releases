namespace SkeinLink.Core.Protocol;

public static class ProtocolConstants
{
    public const int CurrentPairingProtocolVersion = 1;
    public const long MaxPairingOfferLifetimeMs = 10 * 60 * 1000;

    public const int LanPort = 57996;
    public const int FileServerPort = 57997;
    public const int MirrorStreamPort = 57998;
    public const int DefaultCloudRelayPort = 58000;
    public const int MicrophoneStreamPort = 58002;
    public const int LanPeerCheckPort = 58003;

    public const string MdnsServiceType = "_skeinlink._tcp";

    public const string SasAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static readonly Guid BleServiceUuid = Guid.Parse("7e9a1000-6c65-696e-6c69-6e6b00000001");
    public static readonly Guid BleControlCharacteristicUuid = Guid.Parse("7e9a1000-6c65-696e-6c69-6e6b00000002");
    public static readonly Guid BleClipboardCharacteristicUuid = Guid.Parse("7e9a1000-6c65-696e-6c69-6e6b00000003");
    public static readonly Guid BleNotifyPushCharacteristicUuid = Guid.Parse("7e9a1000-6c65-696e-6c69-6e6b00000004");

    public const ushort AoaVendorId = 0x18D1;
    public const ushort AoaProductId = 0x2D00;
    public const ushort AoaProductIdWithAdb = 0x2D01;
}
