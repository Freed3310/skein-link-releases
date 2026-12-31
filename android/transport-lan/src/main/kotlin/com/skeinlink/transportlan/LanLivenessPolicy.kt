package com.skeinlink.transportlan

internal class LanLivenessPolicy(
    nowMillis: Long,
) {
    private var monitoringSinceMillis = nowMillis
    private var lastCheckMillis = nowMillis
    private var monitoring = false

    fun timedOutSilenceMillis(
        nowMillis: Long,
        lastIncomingMillis: Long,
        expectsTraffic: Boolean,
        isInteractive: Boolean,
        isDeviceIdle: Boolean,
    ): Long? {
        val schedulerPaused = nowMillis - lastCheckMillis > CHECK_INTERVAL_MS * 2
        lastCheckMillis = nowMillis
        if (!expectsTraffic || !isInteractive || isDeviceIdle) {
            monitoring = false
            return null
        }
        if (!monitoring || schedulerPaused) {
            monitoringSinceMillis = nowMillis
            monitoring = true
        }
        val silenceMillis = nowMillis - maxOf(lastIncomingMillis, monitoringSinceMillis)
        return silenceMillis.takeIf { it >= TIMEOUT_MS }
    }

    companion object {
        const val CHECK_INTERVAL_MS = 5_000L
        const val TIMEOUT_MS = 15_000L
        private const val FALLBACK_SILENCE_MS = 10_000L

        fun fallbackCanSupersedeLan(
            nowMillis: Long,
            lastIncomingMillis: Long,
        ): Boolean = nowMillis - lastIncomingMillis >= FALLBACK_SILENCE_MS
    }
}
