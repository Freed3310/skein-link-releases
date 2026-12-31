package com.skeinlink.app

import com.skeinlink.core.transport.TransportKind
import com.skeinlink.features.clipboard.ClipboardOutboxEvent
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged

suspend fun syncCurrentClipboard(
    activeTransport: Flow<TransportKind?>,
    currentEvent: Flow<ClipboardOutboxEvent?>,
    send: suspend (ClipboardOutboxEvent) -> Unit,
) {
    activeTransport
        .combine(currentEvent) { transport, event -> transport to event }
        .distinctUntilChanged()
        .collect { (transport, event) ->
            if (transport != null && event != null) {
                send(event)
            }
        }
}
