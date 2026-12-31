package com.skeinlink.features.control

import android.os.SystemClock
import java.util.concurrent.atomic.AtomicLong

internal object ClipboardReaderLaunchGate {
    private const val DUPLICATE_WINDOW_MILLIS = 1_000L
    private val throttle = ClipboardReaderLaunchThrottle(DUPLICATE_WINDOW_MILLIS)

    fun tryAcquire(): Boolean = throttle.tryAcquire(SystemClock.elapsedRealtime())
}

internal class ClipboardReaderLaunchThrottle(
    private val duplicateWindowMillis: Long,
) {
    private val lastLaunchMillis = AtomicLong(NO_LAUNCH)

    init {
        require(duplicateWindowMillis >= 0L)
    }

    fun tryAcquire(nowMillis: Long): Boolean {
        while (true) {
            val previous = lastLaunchMillis.get()
            if (
                previous != NO_LAUNCH &&
                nowMillis >= previous &&
                nowMillis - previous < duplicateWindowMillis
            ) {
                return false
            }
            if (lastLaunchMillis.compareAndSet(previous, nowMillis)) return true
        }
    }

    private companion object {
        const val NO_LAUNCH = Long.MIN_VALUE
    }
}
