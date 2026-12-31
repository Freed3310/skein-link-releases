import Foundation
@testable import SkeinLinkMac

enum WireFixtureCases {
    static var all: [String: Message] {
        [
            "mirror_feedback": .mirrorFeedback(MirrorFeedback(direction: "mac_to_android", presentationTimeUs: 42, receivedFrames: 20, droppedFrames: 2, intervalMillis: 1_000)),
            "remote_minimal": .remoteControl(requestId: "", action: "mac_probe", startX: 0, startY: 0,
                                             endX: 0, endY: 0, durationMs: 0, text: ""),
            "upload_zero": upload(size: 0, port: 1),
            "upload_large": upload(size: Int64.max, port: 65535),
            "upload_success": .storageUploadResult(requestId: "upload-7", transferId: "transfer-7", success: true, error: nil),
            "upload_error": .storageUploadResult(requestId: "upload-7", transferId: "transfer-7", success: false, error: "access_denied"),
            "calendar_minimal": calendar(),
            "calendar_full": calendar(full: true),
            "calendar_deleted": calendar(deleted: true),
            "calendar_result_minimal": .calendarMutationResult(requestId: "calendar-7", localKey: "local-7", eventId: "", accepted: true, error: nil),
            "calendar_result_full": .calendarMutationResult(requestId: "calendar-7", localKey: "local-7", eventId: "event-7", accepted: true, error: nil),
            "calendar_result_error": .calendarMutationResult(requestId: "calendar-7", localKey: "local-7", eventId: "", accepted: false, error: "permission_required"),
            "tunnel_files": .dataTunnelOpen(service: "files", requestId: "tunnel-7"),
            "tunnel_camera": .dataTunnelOpen(service: "camera", requestId: "tunnel-7"),
            "ble_key32": .bleIdentity(staticPublicKey: Data((0..<32).map(UInt8.init))),
            "music_minimal": music(full: false),
            "music_full": music(full: true),
            "music_command_minimal": .musicCommand(sessionId: "session-7", requestId: "music-7", createdAt: Int64.min, action: "play_pause", positionMs: nil, volumeLevel: nil),
            "music_command_seek": .musicCommand(sessionId: "session-7", requestId: "music-7", createdAt: Int64.min, action: "seek_to", positionMs: Int64.max, volumeLevel: nil),
            "music_command_volume": .musicCommand(sessionId: "session-7", requestId: "music-7", createdAt: Int64.min, action: "set_volume", positionMs: nil, volumeLevel: -2_147_483_648),
            "phone_mode": .phoneModeCommand(requestId: "phone-7", createdAt: Int64.max, mode: "ringer", value: "silent"),
            "link_handoff": .linkHandoff(requestId: "link-7", url: "https://example.com/путь?q=тест", createdAt: 9_007_199_254_740_993),
        ]
    }

    static var androidReceiverOnly: [String: Message] {
        [
            "contact_save": .contactSave(requestId: "save-0001", contactId: "contact-0001",
                                         displayName: "Ada Lovelace",
                                         phones: [ContactPhone(label: "mobile", number: "+15551234567")]),
            "place_call": .placeCall(requestId: "call-0001", number: "+15551234567"),
            "send_mms": .sendMms(requestId: "mms-0001", address: "+15551234567", text: "Photo from the Mac",
                                 downloadToken: "token-0001", fileName: "shot.jpg", mimeType: "image/jpeg",
                                 sizeBytes: 204_800, serverPort: 57_997),
        ]
    }

    private static func upload(size: Int64, port: Int) -> Message {
        .storageUploadRequest(requestId: "upload-7", transferId: "transfer-7", destinationDirectoryId: "dir-7",
                              fileName: "Отчёт 📎.txt", mimeType: "text/plain", sizeBytes: size,
                              downloadToken: "token-7", serverPort: port)
    }

    private static func calendar(full: Bool = false, deleted: Bool = false) -> Message {
        .calendarMutation(requestId: "calendar-7", localKey: "local-7", eventId: full || deleted ? "event-7" : "",
                          calendarId: full ? "work" : "", reminder: full, deleted: deleted,
                          title: full ? "Встреча 📅" : "", notes: full ? "строка\n2" : "", location: full ? "Офис" : "",
                          startAt: full ? Int64.min : 0, endAt: full ? Int64.max : 0, allDay: full,
                          timeZoneId: full ? "Europe/Moscow" : "", updatedAt: full ? 9_007_199_254_740_993 : 0)
    }

    private static func music(full: Bool) -> Message {
        .musicState(MusicState(sessionId: "session-7", packageName: "com.example.player", appName: "Player",
                               title: "Песня 🎵", artist: "Artist", isPlaying: full, canPlayPause: true,
                               canSkipPrevious: false, canSkipNext: true, canLike: full, canDislike: full,
                               isLiked: full, isDisliked: full, canSeekTo: full, canSetVolume: full,
                               volumeLevel: full ? 1 : 0, volumeMin: full ? -2_147_483_648 : 0,
                               volumeMax: full ? 2_147_483_647 : 0, positionMs: full ? 9_007_199_254_740_993 : 0,
                               durationMs: Int64.max, artworkJpeg: full ? Data([0xff, 0xd8, 0, 0xff, 0xd9]) : Data()))
    }
}
