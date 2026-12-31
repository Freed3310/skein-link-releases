package com.skeinlink.features.clipboard.history

import android.content.Context

class ClipboardReplayLedger(
    private val dao: ClipboardReplayDao,
    private val clock: () -> Long = { System.currentTimeMillis() },
) {
    suspend fun markIfNew(
        originDeviceId: String,
        eventId: String,
    ): Boolean =
        dao.insert(
            ClipboardReplayEventEntity(
                originDeviceId = originDeviceId,
                eventId = eventId,
                recordedAt = clock(),
            ),
        ) != -1L

    suspend fun clear() = dao.clearAll()

    companion object {
        fun getInstance(
            context: Context,
            namespace: String? = null,
        ): ClipboardReplayLedger =
            ClipboardReplayLedger(ClipboardDatabase.getInstance(context, namespace).clipboardReplayDao())
    }
}
