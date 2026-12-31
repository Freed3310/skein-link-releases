using SkeinLink.Core.Protocol;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class GoldenFixtureTests
{
    private static byte[] LoadFixture(string relativePath)
    {
        var path = Path.Combine(GoldenFixtureLocator.GetGoldenDirectory(), relativePath);
        var hex = File.ReadAllText(path).Trim();
        return Convert.FromHexString(hex);
    }

    [Fact]
    public void PairingPayloadV1MatchesGoldenBytes()
    {
        var expected = LoadFixture("pairing_payload_v1.hex");
        var fp = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var nonce = Enumerable.Range(32, 32).Select(i => (byte)i).ToArray();

        var payload = new PairingPayload(
            protocolVersion: 1,
            macDeviceId: "mac-0001",
            macName: "MacBook Pro",
            macHost: "192.168.1.42",
            macPort: 53100,
            macCertFingerprint: HexColon.Encode(fp),
            pairingNonce: HexColon.Encode(nonce),
            expiresAt: 1_700_000_000_000);

        Assert.Equal(expected, payload.Encode());
        var decoded = PairingPayload.Decode(expected);
        Assert.Equal("mac-0001", decoded.MacDeviceId);
        Assert.Equal(HexColon.Encode(fp), decoded.MacCertFingerprint);
        Assert.Equal(HexColon.Encode(nonce), decoded.PairingNonce);
        Assert.Null(decoded.MacBleStaticKey);
    }

    [Fact]
    public void LanPeerCheckAndActivationFramesMatchGoldenBytes()
    {
        byte[] challenge = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        byte[] nonce = Enumerable.Range(32, 32).Select(i => (byte)i).ToArray();
        byte[] androidKey = Enumerable.Range(64, 32).Select(i => (byte)i).ToArray();
        byte[] macKey = Enumerable.Range(96, 32).Select(i => (byte)i).ToArray();

        Assert.Equal(LoadFixture("lan-peer-check/hello.hex"), LanPeerCheck.Hello("mac-0001", challenge));
        LanPeerCheck.VerifyProof(LoadFixture("lan-peer-check/proof.hex"), challenge);
        Assert.Throws<InvalidLanPeerCheckException>(() =>
            LanPeerCheck.VerifyProof(LoadFixture("lan-peer-check/proof.hex"), new byte[32]));
        Assert.Equal(LoadFixture("lan-peer-check/enrolled.hex"), LanPeerCheck.Result(true, challenge));
        Assert.Equal(LoadFixture("lan-peer-check/not_enrolled.hex"), LanPeerCheck.Result(false, challenge));

        var prepare = Assert.IsType<PreparationCommand.Prepare>(
            LanPeerCheck.ParsePreparationCommand(LoadFixture("lan-peer-check/prepare.hex"), challenge));
        Assert.Equal(nonce, prepare.Nonce);
        Assert.Equal(androidKey, prepare.AndroidPublicKey);
        Assert.Equal(macKey, prepare.ExpectedMacPublicKey);

        var abort = Assert.IsType<PreparationCommand.Abort>(
            LanPeerCheck.ParsePreparationCommand(LoadFixture("lan-peer-check/abort.hex"), challenge));
        Assert.Equal(nonce, abort.Nonce);

        Assert.Equal(LoadFixture("lan-peer-check/prepared.hex"),
            LanPeerCheck.PreparationResult(PreparationState.Prepared, challenge));

        var (revision, ready) = LanPeerCheck.ParseActivation(LoadFixture("lan-peer-check/activate.hex"), challenge, nonce);
        Assert.Equal(37UL, revision);
        Assert.Equal(LoadFixture("lan-peer-check/ready.hex"), ready);

        Assert.Null(LanPeerCheck.ParseRevocationNonce(LoadFixture("lan-peer-check/revoke_legacy.hex"), challenge));
        Assert.Equal(nonce, LanPeerCheck.ParseRevocationNonce(LoadFixture("lan-peer-check/revoke_modern.hex"), challenge));
        Assert.Equal(LoadFixture("lan-peer-check/revoked.hex"), LanPeerCheck.RevocationResult(true, challenge));
    }

    [Fact]
    public void PeerStatusMatchesGoldenBytes()
    {
        var expected = LoadFixture("message_peer_status_v1.hex");
        var message = new Message.PeerStatus(BatteryLevel: 82, Timestamp: 1_700_000_000_000);
        Assert.Equal(expected, MessageCodec.Encode(message));
        var decoded = Assert.IsType<Message.PeerStatus>(MessageCodec.Decode(expected));
        Assert.Equal(82, decoded.BatteryLevel);
        Assert.Equal(1_700_000_000_000, decoded.Timestamp);
    }

    [Fact]
    public void SyncSettingsVariantsMatchGoldenBytes()
    {
        var v1Expected = LoadFixture("message_sync_settings_v1.hex");
        var v1 = new Message.SyncSettings(
            HistoryLimit: 50,
            ClipboardSyncEnabled: false,
            NotificationsEnabled: false,
            DisabledNotificationAppIds: ["com.example.chat"],
            UpdatedAt: 42,
            OriginDeviceId: "android-0001");
        Assert.Equal(v1Expected, MessageCodec.Encode(v1));
        var v1Decoded = Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(v1Expected));
        Assert.Equal(50, v1Decoded.HistoryLimit);
        Assert.Equal("android-0001", v1Decoded.OriginDeviceId);

        var phase15Expected = LoadFixture("message_sync_settings_phase15_v1.hex");
        var phase15 = new Message.SyncSettings(
            HistoryLimit: 20, ClipboardSyncEnabled: true, NotificationsEnabled: true,
            DisabledNotificationAppIds: [], UpdatedAt: 84, OriginDeviceId: "mac-0001",
            CalendarSyncEnabled: true, ReminderSyncEnabled: false);
        Assert.Equal(phase15Expected, MessageCodec.Encode(phase15));
        Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(phase15Expected));

        var intervalExpected = LoadFixture("message_sync_settings_interval_v1.hex");
        var interval = phase15 with { CalendarSyncIntervalMinutes = 15 };
        Assert.Equal(intervalExpected, MessageCodec.Encode(interval));
        Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(intervalExpected));

        var cloudExpected = LoadFixture("message_sync_settings_cloud_fallback_v1.hex");
        var cloud = new Message.SyncSettings(
            HistoryLimit: 20, ClipboardSyncEnabled: true, NotificationsEnabled: true,
            DisabledNotificationAppIds: [], UpdatedAt: 85, OriginDeviceId: "android-0001",
            CloudFallbackEnabled: false);
        Assert.Equal(cloudExpected, MessageCodec.Encode(cloud));
        Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(cloudExpected));

        var otpExpected = LoadFixture("message_sync_settings_one_time_code_v1.hex");
        var otp = new Message.SyncSettings(
            HistoryLimit: 20, ClipboardSyncEnabled: true, NotificationsEnabled: true,
            DisabledNotificationAppIds: [], UpdatedAt: 85, OriginDeviceId: "android-0001",
            OneTimeCodeEnabled: true);
        Assert.Equal(otpExpected, MessageCodec.Encode(otp));
        Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(otpExpected));
    }

    [Fact]
    public void Stage2AMessagesMatchGoldenBytes()
    {
        var clipExpected = LoadFixture("message_clipboard_v1.hex");
        var clipMsg = new Message.Clipboard("hello", 1_700_000_000_000, "evt-0001", "mac-0001");
        Assert.Equal(clipExpected, MessageCodec.Encode(clipMsg));
        var clipDecoded = Assert.IsType<Message.Clipboard>(MessageCodec.Decode(clipExpected));
        Assert.Equal("hello", clipDecoded.Text);
        Assert.Equal(1_700_000_000_000, clipDecoded.Timestamp);
        Assert.Equal("evt-0001", clipDecoded.EventId);
        Assert.Equal("mac-0001", clipDecoded.OriginDeviceId);

        var imgExpected = LoadFixture("message_clipboard_image_v1.hex");
        byte[] samplePng = [0x89, 0x50, 0x4E, 0x47, 0x01, 0x02];
        var imgMsg = new Message.ClipboardImage(samplePng, "image/png", 1_700_000_000_000, "evt-image-0001", "android-0001");
        Assert.Equal(imgExpected, MessageCodec.Encode(imgMsg));
        var imgDecoded = Assert.IsType<Message.ClipboardImage>(MessageCodec.Decode(imgExpected));
        Assert.Equal(samplePng, imgDecoded.Data);
        Assert.Equal("image/png", imgDecoded.MimeType);
        Assert.Equal("evt-image-0001", imgDecoded.EventId);

        var otpExpected = LoadFixture("message_one_time_code_v1.hex");
        var otpMsg = new Message.OneTimeCode("123456", "otp-0001", 1_700_000_000_000, 1_700_000_180_000);
        Assert.Equal(otpExpected, MessageCodec.Encode(otpMsg));
        var otpDecoded = Assert.IsType<Message.OneTimeCode>(MessageCodec.Decode(otpExpected));
        Assert.Equal("123456", otpDecoded.Code);
        Assert.Equal("otp-0001", otpDecoded.RequestId);
        Assert.Equal(1_700_000_180_000, otpDecoded.ExpiresAt);

        var linkExpected = LoadFixture("message_link_handoff_v1.hex");
        var linkMsg = new Message.LinkHandoff("link-7", "https://example.com/путь?q=тест", 9_007_199_254_740_993);
        Assert.Equal(linkExpected, MessageCodec.Encode(linkMsg));
        var linkDecoded = Assert.IsType<Message.LinkHandoff>(MessageCodec.Decode(linkExpected));
        Assert.Equal("link-7", linkDecoded.RequestId);
        Assert.Equal("https://example.com/путь?q=тест", linkDecoded.Url);
        Assert.Equal(9_007_199_254_740_993, linkDecoded.CreatedAt);
    }

    [Fact]
    public void Stage2BNotificationFixturesMatchGoldenBytes()
    {
        var notifExpected = LoadFixture("message_notification_v1.hex");
        var notifMsg = new Message.Notification("com.example.chat", "Chat App", "New message", "Hey there", 1_700_000_000_000);
        Assert.Equal(notifExpected, MessageCodec.Encode(notifMsg));
        Assert.Equal(notifMsg, MessageCodec.Decode(notifExpected));

        var replyCapExpected = LoadFixture("message_notification_reply_capable_v1.hex");
        var replyCapMsg = new Message.Notification(
            "com.example.chat", "Chat App", "New message", "Hey there", 1_700_000_000_000,
            NotificationId: "notification-key", CanOpenOnPhone: true, CanReply: true);
        Assert.Equal(replyCapExpected, MessageCodec.Encode(replyCapMsg));
        Assert.Equal(replyCapMsg, MessageCodec.Decode(replyCapExpected));

        var replyExpected = LoadFixture("message_notification_reply_v1.hex");
        var replyMsg = new Message.NotificationReply("notification-key", "reply-1", 1_700_000_000_000, "Hello");
        Assert.Equal(replyExpected, MessageCodec.Encode(replyMsg));
        Assert.Equal(replyMsg, MessageCodec.Decode(replyExpected));

        var replyResultExpected = LoadFixture("message_notification_reply_result_v1.hex");
        var replyResultMsg = new Message.NotificationReplyResult("reply-1", true, "");
        Assert.Equal(replyResultExpected, MessageCodec.Encode(replyResultMsg));
        Assert.Equal(replyResultMsg, MessageCodec.Decode(replyResultExpected));

        var catalogExpected = LoadFixture("message_notification_app_catalog_v1.hex");
        var catalogMsg = new Message.NotificationAppCatalog(
            "catalog-0001", "Galaxy S24", 0, 1,
            [new NotificationAppInfo("com.example.chat", "Chat App", [0x89, 0x50, 0x4E, 0x47])]);
        Assert.Equal(catalogExpected, MessageCodec.Encode(catalogMsg));
        var catalogDecoded = Assert.IsType<Message.NotificationAppCatalog>(MessageCodec.Decode(catalogExpected));
        Assert.Equal(catalogMsg.CatalogId, catalogDecoded.CatalogId);
        Assert.Equal(catalogMsg.DeviceName, catalogDecoded.DeviceName);
        Assert.Equal(catalogMsg.Apps[0], catalogDecoded.Apps[0]);
    }

    [Fact]
    public void Stage2BMusicPhoneModeAndRemoteScanFixturesMatchGoldenBytes()
    {
        static MusicStateData MakeMusic(bool full) => new(
            SessionId: "session-7",
            PackageName: "com.example.player",
            AppName: "Player",
            Title: "Песня 🎵",
            Artist: "Artist",
            IsPlaying: full,
            CanPlayPause: true,
            CanSkipPrevious: false,
            CanSkipNext: true,
            CanLike: full,
            CanDislike: full,
            IsLiked: full,
            IsDisliked: full,
            CanSeekTo: full,
            CanSetVolume: full,
            VolumeLevel: full ? 1 : 0,
            VolumeMin: full ? int.MinValue : 0,
            VolumeMax: full ? int.MaxValue : 0,
            PositionMs: full ? 9_007_199_254_740_993 : 0,
            DurationMs: long.MaxValue,
            ArtworkJpeg: full ? [0xFF, 0xD8, 0x00, 0xFF, 0xD9] : []);

        var musicMin = new Message.MusicState(MakeMusic(false));
        var musicMinKotlin = LoadFixture("message_music_minimal_v1.hex");
        var musicMinSwift = LoadFixture("message_music_minimal_swift_v1.hex");
        Assert.Equal(musicMin, MessageCodec.Decode(musicMinKotlin));
        Assert.Equal(musicMinSwift, MessageCodec.Encode(musicMin));
        Assert.Equal(musicMin, MessageCodec.Decode(musicMinSwift));

        var musicFull = new Message.MusicState(MakeMusic(true));
        var musicFullKotlin = LoadFixture("message_music_full_v1.hex");
        var musicFullSwift = LoadFixture("message_music_full_swift_v1.hex");
        Assert.Equal(musicFull, MessageCodec.Decode(musicFullKotlin));
        Assert.Equal(musicFullSwift, MessageCodec.Encode(musicFull));
        Assert.Equal(musicFull, MessageCodec.Decode(musicFullSwift));

        var cmdMin = new Message.MusicCommand("session-7", "music-7", long.MinValue, "play_pause");
        var cmdMinBytes = LoadFixture("message_music_command_minimal_v1.hex");
        Assert.Equal(cmdMinBytes, MessageCodec.Encode(cmdMin));
        Assert.Equal(cmdMin, MessageCodec.Decode(cmdMinBytes));
        Assert.Equal(cmdMin, MessageCodec.Decode(LoadFixture("message_music_command_null_v1.hex")));

        var cmdSeek = new Message.MusicCommand("session-7", "music-7", long.MinValue, "seek_to", PositionMs: long.MaxValue);
        var cmdSeekBytes = LoadFixture("message_music_command_seek_v1.hex");
        Assert.Equal(cmdSeekBytes, MessageCodec.Encode(cmdSeek));
        Assert.Equal(cmdSeek, MessageCodec.Decode(cmdSeekBytes));

        var cmdVol = new Message.MusicCommand("session-7", "music-7", long.MinValue, "set_volume", VolumeLevel: int.MinValue);
        var cmdVolBytes = LoadFixture("message_music_command_volume_v1.hex");
        Assert.Equal(cmdVolBytes, MessageCodec.Encode(cmdVol));
        Assert.Equal(cmdVol, MessageCodec.Decode(cmdVolBytes));

        var phoneMode = new Message.PhoneModeCommand("phone-7", long.MaxValue, "ringer", "silent");
        var phoneModeBytes = LoadFixture("message_phone_mode_v1.hex");
        Assert.Equal(phoneModeBytes, MessageCodec.Encode(phoneMode));
        Assert.Equal(phoneMode, MessageCodec.Decode(phoneModeBytes));

        var scanCode = new Message.RemoteScanRequest("scan-1", 1_700_000_060_000);
        var scanCodeBytes = LoadFixture("message_remote_scan_code_v1.hex");
        Assert.Equal(scanCodeBytes, MessageCodec.Encode(scanCode));
        Assert.Equal(scanCode, MessageCodec.Decode(scanCodeBytes));

        var scanDoc = new Message.RemoteScanRequest("scan-1", 1_700_000_600_000, Mode: "document");
        var scanDocBytes = LoadFixture("message_remote_scan_document_v1.hex");
        Assert.Equal(scanDocBytes, MessageCodec.Encode(scanDoc));
        Assert.Equal(scanDoc, MessageCodec.Decode(scanDocBytes));

        var scanPdf = new Message.RemoteScanResult("scan-1", "document", "PDF", "scan-1", null);
        var scanPdfBytes = LoadFixture("message_remote_scan_pdf_v1.hex");
        Assert.Equal(scanPdfBytes, MessageCodec.Encode(scanPdf));
        Assert.Equal(scanPdf, MessageCodec.Decode(scanPdfBytes));
    }

    [Fact]
    public void Stage2CFileStorageAndSyncFixturesMatchGoldenBytes()
    {
        var fileOffer = new Message.FileOffer("transfer-0001", "roadmap.pdf", "application/pdf", 4_194_304, "token-0001", 57_997);
        var fileOfferBytes = LoadFixture("message_file_offer_v1.hex");
        Assert.Equal(fileOfferBytes, MessageCodec.Encode(fileOffer));
        Assert.Equal(fileOffer, MessageCodec.Decode(fileOfferBytes));

        var fileResult = new Message.FileResult("transfer-0001", true, null);
        var fileResultBytes = LoadFixture("message_file_result_v1.hex");
        Assert.Equal(fileResultBytes, MessageCodec.Encode(fileResult));
        Assert.Equal(fileResult, MessageCodec.Decode(fileResultBytes));

        var syncBatch = new Message.SyncFolderBatch(
            "sync-batch-0001", "android-device", 1_700_000_000_000,
            [new SyncFolderEntry(
                "Documents/hello.txt", 5, 1_700_000_000_000,
                "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824",
                null, "version-0001", false)]);
        var syncBatchBytes = LoadFixture("message_sync_folder_batch_v1.hex");
        Assert.Equal(syncBatchBytes, MessageCodec.Encode(syncBatch));
        var syncDecoded = Assert.IsType<Message.SyncFolderBatch>(MessageCodec.Decode(syncBatchBytes));
        Assert.Equal(syncBatch.BatchId, syncDecoded.BatchId);
        Assert.Equal(syncBatch.Entries[0], syncDecoded.Entries[0]);

        var listReq = new Message.StorageListRequest("list-0001", "dir-0001", 250, 250);
        var listReqBytes = LoadFixture("message_storage_list_request_v1.hex");
        Assert.Equal(listReqBytes, MessageCodec.Encode(listReq));
        Assert.Equal(listReq, MessageCodec.Decode(listReqBytes));

        var listResp = new Message.StorageListResponse(
            "list-0001", "dir-0001", "volume-0001", "Download", 0, 1,
            [new StorageEntry("file-0001", "roadmap.pdf", "application/pdf", 4_194_304, 1_700_000_000_000, false)],
            null);
        var listRespBytes = LoadFixture("message_storage_list_response_v1.hex");
        Assert.Equal(listRespBytes, MessageCodec.Encode(listResp));
        var listRespDecoded = Assert.IsType<Message.StorageListResponse>(MessageCodec.Decode(listRespBytes));
        Assert.Equal(listResp.Entries[0], listRespDecoded.Entries[0]);

        var dlReq = new Message.StorageDownloadRequest("download-0001", "transfer-0001", "file-0001");
        var dlReqBytes = LoadFixture("message_storage_download_request_v1.hex");
        Assert.Equal(dlReqBytes, MessageCodec.Encode(dlReq));
        Assert.Equal(dlReq, MessageCodec.Decode(dlReqBytes));

        var dlPreview = new Message.StorageDownloadRequest("preview-0001", "transfer-0001", "file-0001", PreviewOnly: true);
        var dlPreviewBytes = LoadFixture("message_storage_download_preview_request_v1.hex");
        Assert.Equal(dlPreviewBytes, MessageCodec.Encode(dlPreview));
        Assert.Equal(dlPreview, MessageCodec.Decode(dlPreviewBytes));

        var dlSilent = new Message.StorageDownloadRequest("import-0001", "transfer-0001", "file-0001", Silent: true);
        var dlSilentBytes = LoadFixture("message_storage_download_silent_request_v1.hex");
        Assert.Equal(dlSilentBytes, MessageCodec.Encode(dlSilent));
        Assert.Equal(dlSilent, MessageCodec.Decode(dlSilentBytes));

        var dlRes = new Message.StorageDownloadResult("download-0001", "transfer-0001", true, null);
        var dlResBytes = LoadFixture("message_storage_download_result_v1.hex");
        Assert.Equal(dlResBytes, MessageCodec.Encode(dlRes));
        Assert.Equal(dlRes, MessageCodec.Decode(dlResBytes));

        var thumbReq = new Message.StorageThumbnailRequest("thumbnail-0001", "file-0001", 320);
        var thumbReqBytes = LoadFixture("message_storage_thumbnail_request_v1.hex");
        Assert.Equal(thumbReqBytes, MessageCodec.Encode(thumbReq));
        Assert.Equal(thumbReq, MessageCodec.Decode(thumbReqBytes));

        var thumbRes = new Message.StorageThumbnailResult("thumbnail-0001", "file-0001", [0xFF, 0xD8, 0xFF], "image/jpeg", null);
        var thumbResBytes = LoadFixture("message_storage_thumbnail_result_v1.hex");
        Assert.Equal(thumbResBytes, MessageCodec.Encode(thumbRes));
        Assert.Equal(thumbRes, MessageCodec.Decode(thumbResBytes));

        var mutReq = new Message.StorageMutationRequest("mutation-0001", "copy", ["file-0001", "file-0002"], "dir-0001", "");
        var mutReqBytes = LoadFixture("message_storage_mutation_request_v1.hex");
        Assert.Equal(mutReqBytes, MessageCodec.Encode(mutReq));
        var mutReqDecoded = Assert.IsType<Message.StorageMutationRequest>(MessageCodec.Decode(mutReqBytes));
        Assert.Equal(mutReq.EntryIds, mutReqDecoded.EntryIds);
        Assert.Equal(mutReq.DestinationDirectoryId, mutReqDecoded.DestinationDirectoryId);

        var mutRes = new Message.StorageMutationResult("mutation-0001", true, null);
        var mutResBytes = LoadFixture("message_storage_mutation_result_v1.hex");
        Assert.Equal(mutResBytes, MessageCodec.Encode(mutRes));
        Assert.Equal(mutRes, MessageCodec.Decode(mutResBytes));

        var upZero = new Message.StorageUploadRequest("upload-7", "transfer-7", "dir-7", "Отчёт 📎.txt", "text/plain", 0, "token-7", 1);
        var upZeroBytes = LoadFixture("message_upload_zero_v1.hex");
        Assert.Equal(upZeroBytes, MessageCodec.Encode(upZero));
        Assert.Equal(upZero, MessageCodec.Decode(upZeroBytes));

        var upLarge = new Message.StorageUploadRequest("upload-7", "transfer-7", "dir-7", "Отчёт 📎.txt", "text/plain", long.MaxValue, "token-7", 65535);
        var upLargeBytes = LoadFixture("message_upload_large_v1.hex");
        Assert.Equal(upLargeBytes, MessageCodec.Encode(upLarge));
        Assert.Equal(upLarge, MessageCodec.Decode(upLargeBytes));

        var upOk = new Message.StorageUploadResult("upload-7", "transfer-7", true, null);
        var upOkBytes = LoadFixture("message_upload_success_v1.hex");
        Assert.Equal(upOkBytes, MessageCodec.Encode(upOk));
        Assert.Equal(upOk, MessageCodec.Decode(upOkBytes));
        Assert.Equal(upOk, MessageCodec.Decode(LoadFixture("message_upload_null_v1.hex")));
        Assert.Equal(upOkBytes, MessageCodec.Encode(MessageCodec.Decode(LoadFixture("message_upload_null_v1.hex"))));

        var upErr = new Message.StorageUploadResult("upload-7", "transfer-7", false, "access_denied");
        var upErrBytes = LoadFixture("message_upload_error_v1.hex");
        Assert.Equal(upErrBytes, MessageCodec.Encode(upErr));
        Assert.Equal(upErr, MessageCodec.Decode(upErrBytes));
    }

    [Fact]
    public void BleIdentityAndUnpairMatchGoldenBytes()
    {
        var key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var bleExpected = LoadFixture("message_ble_key32_v1.hex");
        Assert.Equal(bleExpected, MessageCodec.Encode(new Message.BleIdentity(key)));
        var bleDecoded = Assert.IsType<Message.BleIdentity>(MessageCodec.Decode(bleExpected));
        Assert.Equal(key, bleDecoded.StaticPublicKey);

        var unpairExpected = LoadFixture("message_unpair_v1.hex");
        Assert.Equal(unpairExpected, MessageCodec.Encode(Message.Unpair.Instance));
        Assert.IsType<Message.Unpair>(MessageCodec.Decode(unpairExpected));
    }

    [Theory]
    [InlineData("message_envelope_zero.hex", 0)]
    [InlineData("message_envelope_future.hex", 2)]
    [InlineData("message_envelope_int32_max.hex", 2147483647)]
    public void UnsupportedEnvelopeVersionsThrow(string file, int expectedVersion)
    {
        var bytes = LoadFixture(file);
        var ex = Assert.Throws<UnsupportedProtocolVersionException>(() => MessageCodec.Decode(bytes));
        Assert.Equal(expectedVersion, ex.Found);
        Assert.Equal(1, ex.Supported);
    }

    [Fact]
    public void Stage3BPersonalDataFixturesMatchByteForByte()
    {
        var contactList = new Message.ContactList(
            "contacts-0001",
            [new ContactInfo("contact-1", "Anna", [new ContactPhone("Mobile", "+1 555 0100")])],
            null);
        var contactListBytes = LoadFixture("message_contact_list_v1.hex");
        Assert.Equal(contactListBytes, MessageCodec.Encode(contactList));
        Assert.Equal(contactList, MessageCodec.Decode(contactListBytes));

        var contactSave = new Message.ContactSave(
            "save-0001",
            "contact-0001",
            "Ada Lovelace",
            [new ContactPhone("mobile", "+15551234567")]);
        var contactSaveBytes = LoadFixture("message_contact_save_v1.hex");
        Assert.Equal(contactSaveBytes, MessageCodec.Encode(contactSave));
        Assert.Equal(contactSave, MessageCodec.Decode(contactSaveBytes));

        var smsThread = new Message.SmsThread(
            "sms-0001",
            "thread-1",
            "+15550100",
            "Anna",
            [new SmsItem("message-1", "Hello", 1_700_000_000_000, false)],
            null);
        var smsThreadBytes = LoadFixture("message_sms_thread_v1.hex");
        Assert.Equal(smsThreadBytes, MessageCodec.Encode(smsThread));
        Assert.Equal(smsThread, MessageCodec.Decode(smsThreadBytes));

        var sendMms = new Message.SendMms(
            "mms-0001",
            "+15551234567",
            "Photo from the Mac",
            "token-0001",
            "shot.jpg",
            "image/jpeg",
            204_800,
            57_997);
        var sendMmsBytes = LoadFixture("message_send_mms_v1.hex");
        Assert.Equal(sendMmsBytes, MessageCodec.Encode(sendMms));
        Assert.Equal(sendMms, MessageCodec.Decode(sendMmsBytes));

        var callState = new Message.CallState("ringing", "+15550100", "Anna", 0, false);
        var callStateBytes = LoadFixture("message_call_state_v1.hex");
        Assert.Equal(callStateBytes, MessageCodec.Encode(callState));
        Assert.Equal(callState, MessageCodec.Decode(callStateBytes));

        var placeCall = new Message.PlaceCall("call-0001", "+15551234567");
        var placeCallBytes = LoadFixture("message_place_call_v1.hex");
        Assert.Equal(placeCallBytes, MessageCodec.Encode(placeCall));
        Assert.Equal(placeCall, MessageCodec.Decode(placeCallBytes));
    }

    [Fact]
    public void UnknownLaterStageMessagesDecodeSafely()
    {
        var calBytes = LoadFixture("message_calendar_full_v1.hex");
        var msg = MessageCodec.Decode(calBytes);
        var unknown = Assert.IsType<Message.Unknown>(msg);
        Assert.Equal("calendar_mutation", unknown.SerialName);
    }
}
