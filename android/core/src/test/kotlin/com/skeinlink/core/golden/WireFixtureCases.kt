package com.skeinlink.core.golden

import com.skeinlink.core.protocol.Message

internal object WireFixtureCases {
    fun all(): Map<String, Message> =
        mapOf(
            "mirror_feedback" to Message.MirrorFeedback("mac_to_android", 42, 20, 2, 1_000),
            "remote_minimal" to Message.RemoteControl(requestId = "", action = "mac_probe"),
            "upload_zero" to upload(0, 1),
            "upload_large" to upload(Long.MAX_VALUE, 65535),
            "upload_success" to Message.StorageUploadResult("upload-7", "transfer-7", true),
            "upload_error" to Message.StorageUploadResult("upload-7", "transfer-7", false, "access_denied"),
            "calendar_minimal" to Message.CalendarMutation("calendar-7", "local-7"),
            "calendar_full" to
                Message.CalendarMutation(
                    requestId = "calendar-7",
                    localKey = "local-7",
                    eventId = "event-7",
                    calendarId = "work",
                    reminder = true,
                    title = "Встреча 📅",
                    notes = "строка\n2",
                    location = "Офис",
                    startAt = Long.MIN_VALUE,
                    endAt = Long.MAX_VALUE,
                    allDay = true,
                    timeZoneId = "Europe/Moscow",
                    updatedAt = 9_007_199_254_740_993,
                ),
            "calendar_deleted" to
                Message.CalendarMutation("calendar-7", "local-7", eventId = "event-7", deleted = true),
            "calendar_result_minimal" to Message.CalendarMutationResult("calendar-7", "local-7", accepted = true),
            "calendar_result_full" to Message.CalendarMutationResult("calendar-7", "local-7", "event-7", true),
            "calendar_result_error" to
                Message.CalendarMutationResult(
                    "calendar-7",
                    "local-7",
                    accepted = false,
                    error = "permission_required",
                ),
            "tunnel_files" to Message.DataTunnelOpen("files", "tunnel-7"),
            "tunnel_camera" to Message.DataTunnelOpen("camera", "tunnel-7"),
            "ble_key32" to Message.BleIdentity(ByteArray(32) { it.toByte() }),
            "music_minimal" to music(full = false),
            "music_full" to music(full = true),
            "music_command_minimal" to musicCommand("play_pause"),
            "music_command_seek" to musicCommand("seek_to", position = Long.MAX_VALUE),
            "music_command_volume" to musicCommand("set_volume", volume = Int.MIN_VALUE),
            "phone_mode" to Message.PhoneModeCommand("phone-7", Long.MAX_VALUE, "ringer", "silent"),
            "link_handoff" to Message.LinkHandoff("link-7", "https://example.com/путь?q=тест", 9_007_199_254_740_993),
        )

    private fun upload(
        size: Long,
        port: Int,
    ) = Message.StorageUploadRequest(
        "upload-7",
        "transfer-7",
        "dir-7",
        "Отчёт 📎.txt",
        "text/plain",
        size,
        "token-7",
        port,
    )

    private fun music(full: Boolean) =
        Message.MusicState(
            sessionId = "session-7",
            packageName = "com.example.player",
            appName = "Player",
            title = "Песня 🎵",
            artist = "Artist",
            isPlaying = full,
            canPlayPause = true,
            canSkipPrevious = false,
            canSkipNext = true,
            positionMs = if (full) 9_007_199_254_740_993 else 0,
            durationMs = Long.MAX_VALUE,
            artworkJpeg =
                if (full) byteArrayOf(0xff.toByte(), 0xd8.toByte(), 0, 0xff.toByte(), 0xd9.toByte()) else byteArrayOf(),
            canLike = full,
            canDislike = full,
            isLiked = full,
            isDisliked = full,
            canSeekTo = full,
            canSetVolume = full,
            volumeLevel = if (full) 1 else 0,
            volumeMin = if (full) Int.MIN_VALUE else 0,
            volumeMax = if (full) Int.MAX_VALUE else 0,
        )

    private fun musicCommand(
        action: String,
        position: Long? = null,
        volume: Int? = null,
    ) = Message.MusicCommand("session-7", "music-7", Long.MIN_VALUE, action, position, volume)
}
