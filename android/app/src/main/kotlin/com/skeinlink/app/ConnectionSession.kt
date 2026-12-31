package com.skeinlink.app

import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.selects.select

internal suspend fun runConnectionSession(
    runTransport: suspend () -> Unit,
    syncOutbound: suspend () -> Unit,
    collectIncoming: suspend () -> Unit,
) = coroutineScope {
    val workers =
        listOf(
            launch { runTransport() },
            launch { syncOutbound() },
            launch { collectIncoming() },
        )
    try {
        select<Unit> {
            workers.forEach { worker -> worker.onJoin { } }
        }
    } finally {
        workers.forEach { it.cancel() }
    }
}
