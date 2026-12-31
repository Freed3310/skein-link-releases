package com.skeinlink.features.clipboard.history

import androidx.room.Entity

@Entity(
    tableName = "clipboard_replay_events",
    primaryKeys = ["originDeviceId", "eventId"],
)
data class ClipboardReplayEventEntity(
    val originDeviceId: String,
    val eventId: String,
    val recordedAt: Long,
)
