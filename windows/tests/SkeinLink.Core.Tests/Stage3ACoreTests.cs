using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using SkeinLink.Core.Cloud;
using SkeinLink.Core.Crypto;
using SkeinLink.Core.Framing;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Routing;
using SkeinLink.Core.Settings;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage3ACoreTests
{
    private static byte[] LoadGolden(string relativePath)
    {
        var path = Path.Combine(GoldenFixtureLocator.GetGoldenDirectory(), relativePath);
        return Convert.FromHexString(File.ReadAllText(path).Trim());
    }

    [Fact]
    public void NoiseXXRevision34CacophonyVectorMatchesByteForByte()
    {
        var initiator = NoiseXXHandshake.CreateInitiator(
            new BleX25519KeyPair(Convert.FromHexString("e61ef9919cde45dd5f82166404bd08e38bceb5dfdfded0a34c8df7ed542214d1")),
            Convert.FromHexString("4a6f686e2047616c74"),
            new BleX25519KeyPair(Convert.FromHexString("893e28b9dc6ca8d611ab664754b8ceb7bac5117349a4439a6b0569da977c464a")));
        var responder = NoiseXXHandshake.CreateResponder(
            new BleX25519KeyPair(Convert.FromHexString("4a3acbfdb163dec651dfa3194dece676d437029c62a408b4c5ea9114246e4893")),
            Convert.FromHexString("4a6f686e2047616c74"),
            new BleX25519KeyPair(Convert.FromHexString("bbdb4cdbd309f1a1f2e1456967fe288cadd6f712d65dc7b7793d5e63da6b375b")));

        var msg1 = initiator.WriteMessage(Convert.FromHexString("4c756477696720766f6e204d69736573"));
        Assert.Equal(
            Convert.FromHexString("ca35def5ae56cec33dc2036731ab14896bc4c75dbb07a61f879f8e3afa4c79444c756477696720766f6e204d69736573"),
            msg1);
        Assert.Equal(Convert.FromHexString("4c756477696720766f6e204d69736573"), responder.ReadMessage(msg1));

        var msg2 = responder.WriteMessage(Convert.FromHexString("4d757272617920526f746862617264"));
        Assert.Equal(
            Convert.FromHexString(
                "95ebc60d2b1fa672c1f46a8aa265ef51bfe38e7ccb39ec5be34069f144808843" +
                "81cbad1f276e038c48378ffce2b65285e08d6b68aaa3629a5a8639392490e5b9" +
                "bd5269c2f1e4f488ed8831161f19b7815528f8982ffe09be9b5c412f8a0db50f" +
                "8814c7194e83f23dbd8d162c9326ad"),
            msg2);
        Assert.Equal(Convert.FromHexString("4d757272617920526f746862617264"), initiator.ReadMessage(msg2));

        var msg3 = initiator.WriteMessage(Convert.FromHexString("462e20412e20486179656b"));
        Assert.Equal(
            Convert.FromHexString(
                "c7195ffacac1307ff99046f219750fc47693e23c3cb08b89c2af808b444850a80" +
                "ae475b9df0f169ae80a89be0865b57f58c9fea0d4ec82a286427402f113e4b6ae" +
                "769a1d95941d49b25030"),
            msg3);
        Assert.Equal(Convert.FromHexString("462e20412e20486179656b"), responder.ReadMessage(msg3));

        Assert.True(initiator.IsComplete);
        Assert.True(responder.IsComplete);
        Assert.Equal(
            Convert.FromHexString("c8e5f64e846193be2a834104c2a009868d6c9f3bd3c186299888b488b2f1f58e"),
            initiator.GetHandshakeHash());
        Assert.Equal(initiator.GetHandshakeHash(), responder.GetHandshakeHash());

        var iKeys = initiator.SplitKeys();
        var rKeys = responder.SplitKeys();
        Assert.Equal(iKeys.SendKey, rKeys.ReceiveKey);
        Assert.Equal(iKeys.ReceiveKey, rKeys.SendKey);
        Assert.Equal(
            Convert.FromHexString("96763ed773f8e47bb3712f0e29b3060ffc956ffc146cee53d5e1df"),
            NoiseTransportEncrypt(rKeys.SendKey, 0, Convert.FromHexString("4361726c204d656e676572")));
        Assert.Equal(
            Convert.FromHexString("3e40f15f6f3a46ae446b253bf8b1d9ffb6ed9b174d272328ff91a7e2e5c79c07f5"),
            NoiseTransportEncrypt(iKeys.SendKey, 0, Convert.FromHexString("4a65616e2d426170746973746520536179")));
    }

    [Fact]
    public void SkeinLinkNoiseV2VectorMatchesAndroidAndMacByteForByte()
    {
        static BleX25519KeyPair SeqKey(byte start) =>
            new(Enumerable.Range(0, 32).Select(i => unchecked((byte)(start + i))).ToArray());

        var iStatic = SeqKey(0x00);
        var rStatic = SeqKey(0x40);
        var initiator = new SkeinLinkNoiseInitiator(iStatic, SessionDomain.BleV2, rStatic.PublicKeyRaw, SeqKey(0x20));
        var responder = new SkeinLinkNoiseResponder(rStatic, SessionDomain.BleV2, iStatic.PublicKeyRaw, SeqKey(0x60));

        var one = initiator.MessageOne();
        var two = responder.ReceiveMessageOne(one);
        var three = initiator.ReceiveMessageTwo(two);
        var finished = responder.ReceiveMessageThree(three);
        var iSession = initiator.ReceiveFinished(finished.Message);
        var i2r = iSession.SendCipher.Encrypt("golden-i2r"u8);
        var r2i = finished.Session.SendCipher.Encrypt("golden-r2i"u8);

        Assert.Equal(Convert.FromHexString("534b413201358072d6365880d1aeea329adf9121383851ed21a28e3b75e965d0d2cd166254"), one);
        Assert.Equal(
            Convert.FromHexString(
                "534b413202675dd574ed7789310b3d2e7681f3790b466c773b1521fecf36577958371ea52f" +
                "7e1866de56d6c9b805d589b5e65bd14858f21fba6e576ce64993fbf55eb0045703b766a" +
                "f1664dde30e648ab4ebf5688212807f8d3eb25eda125a2d17a81729a0"),
            two);
        Assert.Equal(
            Convert.FromHexString("534b4132031dc00df062a51249321a8f8349c312567dc00ed837b5fc3fa4c72162d39a4973cf997040237ad47781060f8aafe19e3f6b4026cbeec9ed988f2fccef071e3f6a"),
            three);
        Assert.Equal(
            Convert.FromHexString("534b41320400000000000000000000000068fab73bcb3b675dd90a85b1fe743bbcccf92635705cf7346a5300ee337f1647ba98acc178627a2cb859accf8669dfa218435d19f32baba299f45c1714843e30d1dc9a785262b07b6d"),
            finished.Message);
        Assert.Equal(Convert.FromHexString("f245bd5c184b7b70fab610f6c77c6b0088613a03751fd56e64dfc94834ddced4"), iSession.HandshakeHash);
        Assert.Equal(Convert.FromHexString("000000000000000000000000f9df90467f511b344c7de60ca2ebea5a2e064e32dcd34b0a4af9"), i2r);
        Assert.Equal(Convert.FromHexString("000000000000000000000001a583f4a67fd6a311cd0f75079652a0ea934e380c701f42353e08"), r2i);
    }

    [Fact]
    public void SkeinLinkNoiseRejectsV1DomainWrongPinLowOrderAndCrossDomain()
    {
        var iStatic = BleX25519KeyPair.Generate();
        var rStatic = BleX25519KeyPair.Generate();

        Assert.Throws<NoiseHandshakeException>(() => new SkeinLinkNoiseInitiator(iStatic, SessionDomain.Ble, rStatic.PublicKeyRaw));

        var badType = "SKA2"u8.ToArray().Concat(new byte[] { 2 }).Concat(new byte[32]).ToArray();
        Assert.Throws<NoiseHandshakeException>(() => new SkeinLinkNoiseResponder(rStatic, SessionDomain.BleV2).ReceiveMessageOne(badType));

        var lowOrder = "SKA2"u8.ToArray().Concat(new byte[] { 1 }).Concat(new byte[32]).ToArray();
        Assert.Throws<NoiseHandshakeException>(() => new SkeinLinkNoiseResponder(rStatic, SessionDomain.BleV2).ReceiveMessageOne(lowOrder));

        var wrongPin = Enumerable.Repeat((byte)1, 32).ToArray();
        var pinnedInit = new SkeinLinkNoiseInitiator(iStatic, SessionDomain.BleV2, wrongPin);
        var resp = new SkeinLinkNoiseResponder(rStatic, SessionDomain.BleV2, iStatic.PublicKeyRaw);
        Assert.Throws<NoiseHandshakeException>(() => pinnedInit.ReceiveMessageTwo(resp.ReceiveMessageOne(pinnedInit.MessageOne())));

        var usbInit = new SkeinLinkNoiseInitiator(iStatic, SessionDomain.UsbV2);
        var bleResp = new SkeinLinkNoiseResponder(rStatic, SessionDomain.BleV2);
        Assert.Throws<NoiseHandshakeException>(() => usbInit.ReceiveMessageTwo(bleResp.ReceiveMessageOne(usbInit.MessageOne())));
    }

    [Fact]
    public void BleSessionCipherUsesBigEndianNonceRejectsReplayAndExhaustion()
    {
        var key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var sender = new BleSessionCipher(key);
        var receiver = new BleSessionCipher(key);

        var first = sender.Encrypt("hello over BLE"u8);
        var second = sender.Encrypt("hello over BLE"u8);

        Assert.Equal(new byte[12], first[..12]);
        Assert.Equal(new byte[11], second[..11]);
        Assert.Equal((byte)1, second[11]);

        Assert.Equal("hello over BLE"u8.ToArray(), receiver.Decrypt(first));
        Assert.Throws<BleCryptoException>(() => receiver.Decrypt(first));
        Assert.Equal("hello over BLE"u8.ToArray(), new BleSessionCipher(key).Decrypt(second));

        var tampered = (byte[])first.Clone();
        tampered[^1] ^= 1;
        Assert.Throws<BleCryptoException>(() => new BleSessionCipher(key).Decrypt(tampered));

        var exhausted = new BleSessionCipher(key, initialEncryptionCounter: ulong.MaxValue);
        Assert.Throws<BleCryptoException>(() => exhausted.Encrypt(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void BleFramingDiscoveryUuidAndStartupGateMatchContract()
    {
        var frame = new BleFrame(0x1234, 0x0102, 0x0304, [0xAA, 0xBB]);
        var encoded = BleFrameCodec.Encode(frame);
        Assert.Equal(new byte[] { 0x12, 0x34, 0x01, 0x02, 0x03, 0x04, 0xAA, 0xBB }, encoded);
        Assert.Equal(frame, BleFrameCodec.Decode(encoded));

        var payload = Enumerable.Range(0, 23).Select(i => (byte)i).ToArray();
        var chunks = BleFrameCodec.Chunk(42, payload, 7);
        Assert.Equal(4, chunks.Count);
        var reassembler = new BleFrameReassembler();
        Assert.Null(reassembler.Accept(chunks[2]));
        Assert.Null(reassembler.Accept(chunks[0]));
        Assert.Null(reassembler.Accept(chunks[3]));
        Assert.Equal(payload, reassembler.Accept(chunks[1]));

        var bounded = new BleFrameReassembler(maximumPendingMessages: 1, maximumChunksPerMessage: 2, maximumPayloadSize: 3);
        Assert.Null(bounded.Accept(new BleFrame(1, 0, 2, [1])));
        Assert.Throws<BleFrameException>(() => bounded.Accept(new BleFrame(2, 0, 2, [1])));
        bounded.Reset();
        Assert.Throws<BleFrameException>(() => bounded.Accept(new BleFrame(1, 0, 1, [1, 2, 3, 4])));

        var nonce = Enumerable.Range(32, 32).Select(i => (byte)i).ToArray();
        var discoveryGuid = BleGattProfile.DiscoveryUuid(nonce);
        Assert.Equal(LoadGolden("lan-peer-check/ble_discovery.hex"), discoveryGuid.ToByteArray(bigEndian: true));

        Assert.Equal(14, BleGattProfile.MaximumChunkDataSize(23));
        Assert.Equal(506, BleGattProfile.MaximumChunkDataSize(517));

        var gate = new BleStartupSyncGate();
        Assert.True(gate.Begin(hasActiveLanConnection: true));
        Assert.False(gate.IsWaitingForCatalog);
        Assert.False(gate.CatalogCompleted());

        Assert.False(gate.Begin(hasActiveLanConnection: false));
        Assert.True(gate.IsWaitingForCatalog);
        Assert.True(gate.CatalogCompleted());
        Assert.False(gate.CatalogCompleted());
    }

    [Fact]
    public void CloudRendezvousAndRelayProtocolMatchCrossPlatformVectors()
    {
        var local = new BleX25519KeyPair(Convert.FromHexString("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f"));
        var remotePublic = Convert.FromHexString("358072d6365880d1aeea329adf9121383851ed21a28e3b75e965d0d2cd166254");

        var cred = CloudRendezvous.Credential("mac-1", local, remotePublic, service: "files", epoch: 42);
        Assert.Equal(Convert.FromHexString("000000000000002a705aa7693108d5147680bbe50131888228aedc1fee75ceba"), cred.Proof);
        Assert.Equal(Convert.FromHexString("a704c8bdbdb25421343cf0f33c074d0068979c9d3e5861757c897b35a497c566"), cred.ChannelId);

        var reqCred = CloudRendezvous.Credential("mac-1", local, remotePublic, service: "files", epoch: 42, requestId: "request-1");
        Assert.Equal(Convert.FromHexString("000000000000002a705aa7693108d5147680bbe501bb63359a4c33b78a42fe6c"), reqCred.Proof);
        Assert.Equal(Convert.FromHexString("e58cb6f1ed203d09144c178d3260bf7552992756d584b9f5a61da36e316c86c2"), reqCred.ChannelId);

        var reg = CloudRelayProtocol.RegistrationFrame(cred);
        Assert.Equal(73, reg.Length);
        Assert.Equal("SKLNK-R2"u8.ToArray(), reg[..8]);
        Assert.Equal((byte)1, reg[8]);
        Assert.Equal(cred.ChannelId, reg[9..41]);
        Assert.Equal(cred.Proof, reg[41..73]);

        var hello = new byte[16];
        "SKLNK-E2"u8.CopyTo(hello);
        BinaryPrimitives.WriteUInt64BigEndian(hello.AsSpan(8, 8), 42);
        Assert.Equal(42, CloudRelayProtocol.ParseEpochFromHello(hello));
        "SKLNK-E1"u8.CopyTo(hello);
        Assert.Throws<CloudRelayProtocolException>(() => CloudRelayProtocol.ParseEpochFromHello(hello));

        Assert.Equal("relay.example.com:58000", CloudRelayConfiguration.NormalizedAddress("Relay.Example.COM"));
        Assert.Equal("192.168.1.5:58123", CloudRelayConfiguration.NormalizedAddress("192.168.1.5:58123"));
        Assert.Equal(string.Empty, CloudRelayConfiguration.NormalizedAddress("   "));
        Assert.Null(CloudRelayConfiguration.NormalizedAddress("https://example.com"));
        Assert.Null(CloudRelayConfiguration.NormalizedAddress("example.com:0"));
        Assert.Null(CloudRelayConfiguration.NormalizedAddress("example.com:65536"));

        var existing = new RelaySetting("a.example.com:58000", 100);
        Assert.Null(RelaySetting.Receive("b.example.com:58000", 99, existing));
        Assert.Null(RelaySetting.Receive("a.example.com:58000", 100, existing));
        Assert.Equal("b.example.com:58000", RelaySetting.Receive("b.example.com:58000", 100, existing)?.Address);
        Assert.Equal("a.example.com:58000", RelaySetting.Receive("a.example.com:58000", 101, existing)?.Address);
    }

    [Fact]
    public void Stage3AGoldenFixturesMatchByteForByte()
    {
        var filesBytes = LoadGolden("message_tunnel_files_v1.hex");
        var filesMsg = new Message.DataTunnelOpen("files", "tunnel-7");
        Assert.Equal(filesBytes, MessageCodec.Encode(filesMsg));
        Assert.Equal(filesMsg, MessageCodec.Decode(filesBytes));

        var camBytes = LoadGolden("message_tunnel_camera_v1.hex");
        var camMsg = new Message.DataTunnelOpen("camera", "tunnel-7");
        Assert.Equal(camBytes, MessageCodec.Encode(camMsg));
        Assert.Equal(camMsg, MessageCodec.Decode(camBytes));

        var cloudFallbackBytes = LoadGolden("message_sync_settings_cloud_fallback_v1.hex");
        var cloudFallbackMsg = new Message.SyncSettings(
            HistoryLimit: 20,
            ClipboardSyncEnabled: true,
            NotificationsEnabled: true,
            DisabledNotificationAppIds: [],
            UpdatedAt: 85,
            OriginDeviceId: "android-0001",
            TransportPriority: [],
            AutoHotspotWhenNoLan: false,
            CloudFallbackEnabled: false);
        Assert.Equal(cloudFallbackBytes, MessageCodec.Encode(cloudFallbackMsg));
        var decoded = Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(cloudFallbackBytes));
        Assert.Equal(false, decoded.CloudFallbackEnabled);
    }

    [Fact]
    public void TransportRoutingPolicyEnforcesGroupingAndBleRestrictions()
    {
        Assert.Equal(["usb", "lan", "cloud", "ble"], TransportPriorityDefaults.Normalize(["hotspot", "usb", "cloud", "ble"]));
        Assert.Equal(["usb", "lan", "ble"], TransportPriorityDefaults.VisibleOrder(["usb", "lan", "cloud", "ble"]));
        Assert.Equal("INTERNET", TransportPriorityDefaults.DisplayName("lan"));
        Assert.Equal("INTERNET", TransportPriorityDefaults.DisplayName("cloud"));

        var order = TransportPriorityDefaults.Normalize(["ble", "lan", "usb"]);
        Assert.Equal("ble", TransportRoutingPolicy.SelectedTransportId(order, new HashSet<string> { "lan", "ble" }));
        Assert.Equal("lan", TransportRoutingPolicy.SelectedBulkTransportId(order, new HashSet<string> { "lan", "ble" }, cloudFallbackEnabled: true));
        Assert.Null(TransportRoutingPolicy.SelectedBulkTransportId(order, new HashSet<string> { "ble" }, cloudFallbackEnabled: true));
        Assert.Null(TransportRoutingPolicy.SelectedBulkTransportId(order, new HashSet<string> { "cloud" }, cloudFallbackEnabled: false));

        var now = DateTimeOffset.UtcNow;
        Assert.False(TransportRoutingPolicy.FallbackTrafficCanSupersedeLan("ble", now.AddSeconds(-5), now, TimeSpan.FromSeconds(10)));
        Assert.True(TransportRoutingPolicy.FallbackTrafficCanSupersedeLan("ble", now.AddSeconds(-10), now, TimeSpan.FromSeconds(10)));
        Assert.True(TransportRoutingPolicy.FallbackTrafficCanSupersedeLan("cloud", null, now, TimeSpan.FromSeconds(10)));

        Assert.False(TransportRoutingPolicy.ShouldRevalidateBleSidecar("lan", "ble", now.AddSeconds(-5), now, TimeSpan.FromSeconds(10)));
        Assert.True(TransportRoutingPolicy.ShouldRevalidateBleSidecar("lan", "ble", now.AddSeconds(-10), now, TimeSpan.FromSeconds(10)));

        Assert.True(TransportRoutingPolicy.IsAllowedOverBle(new Message.Clipboard("hi", 1, "e1", "d1")));
        Assert.True(TransportRoutingPolicy.IsAllowedOverBle(new Message.ClipboardImage(new byte[1024], "image/png", 1, "e1", "d1")));
        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.ClipboardImage(new byte[128 * 1024], "image/png", 1, "e1", "d1")));
        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.FileOffer("t1", "a.bin", "application/octet-stream", 10, "tok", 57997)));
        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.DataTunnelOpen("files", "req-1")));
        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.StorageListRequest("r1", "dir", 0, 50)));
        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.Unknown("mirror_request", CborValue.MakeMap())));
    }

    [Fact]
    public void PeerPlatformAdditiveFieldRoundTripsAndStaysOptional()
    {
        var fp = HexColon.Encode(new byte[32]);
        var nonce = HexColon.Encode(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());

        var payloadWithout = new PairingPayload(1, "win-1", "PC", "192.168.0.2", 57996, fp, nonce, 1_700_000_000_000L);
        var decodedWithout = PairingPayload.Decode(payloadWithout.Encode());
        Assert.Null(decodedWithout.PeerPlatform);

        var payloadWith = new PairingPayload(1, "win-1", "PC", "192.168.0.2", 57996, fp, nonce, 1_700_000_000_000L, peerPlatform: "windows");
        var decodedWith = PairingPayload.Decode(payloadWith.Encode());
        Assert.Equal("windows", decodedWith.PeerPlatform);

        var statusWithout = new Message.PeerStatus(80, 123L, IsCharging: true);
        var decodedStatusWithout = Assert.IsType<Message.PeerStatus>(MessageCodec.Decode(MessageCodec.Encode(statusWithout)));
        Assert.Null(decodedStatusWithout.PeerPlatform);

        var statusWith = new Message.PeerStatus(80, 123L, IsCharging: true, PeerPlatform: "windows");
        var decodedStatusWith = Assert.IsType<Message.PeerStatus>(MessageCodec.Decode(MessageCodec.Encode(statusWith)));
        Assert.Equal("windows", decodedStatusWith.PeerPlatform);
    }

    private static byte[] NoiseTransportEncrypt(byte[] key, ulong counter, byte[] plaintext)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4, 8), counter);
        var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
        cipher.Init(true, new AeadParameters(new KeyParameter(key), 128, nonce));
        var output = new byte[cipher.GetOutputSize(plaintext.Length)];
        int off = cipher.ProcessBytes(plaintext, 0, plaintext.Length, output, 0);
        cipher.DoFinal(output, off);
        return output;
    }
}
