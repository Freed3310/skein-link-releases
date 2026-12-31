package com.skeinlink.transportble

internal class BleReconnectWindow {
    private var untilMs = 0L

    fun onAuthenticatedDisconnect(nowMs: Long) {
        untilMs = nowMs + FAST_RECONNECT_MS
    }

    fun remainingMs(nowMs: Long): Int = (untilMs - nowMs).coerceAtLeast(0L).toInt()

    fun clear() {
        untilMs = 0L
    }

    private companion object {
        const val FAST_RECONNECT_MS = 12_000L
    }
}
