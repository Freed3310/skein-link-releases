package com.skeinlink.features.files

import kotlinx.coroutines.channels.ReceiveChannel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.withTimeoutOrNull

internal enum class SyncFolderPass { IDLE, SENT, RETRY }

internal class SyncFolderPoller {
    suspend fun run(
        changes: ReceiveChannel<Unit>,
        sync: suspend () -> SyncFolderPass,
    ) {
        var idleDelay = INITIAL_DELAY_MS
        var retryDelay = INITIAL_DELAY_MS
        while (currentCoroutineContext().isActive) {
            val result = sync()
            if (result == SyncFolderPass.RETRY) {
                delay(retryDelay)
                retryDelay = (retryDelay * 2).coerceAtMost(MAX_DELAY_MS)
                idleDelay = INITIAL_DELAY_MS
                continue
            }
            retryDelay = INITIAL_DELAY_MS
            val wait = if (result == SyncFolderPass.SENT) ACTIVE_DELAY_MS else idleDelay
            var notified = false
            withTimeoutOrNull(wait) {
                changes.receive()
                notified = true
                delay(ACTIVE_DELAY_MS)
            }
            idleDelay =
                if (notified || result == SyncFolderPass.SENT) {
                    INITIAL_DELAY_MS
                } else {
                    (idleDelay * 2).coerceAtMost(MAX_DELAY_MS)
                }
        }
    }

    private companion object {
        const val INITIAL_DELAY_MS = 10_000L
        const val MAX_DELAY_MS = 60_000L
        const val ACTIVE_DELAY_MS = 2_000L
    }
}
