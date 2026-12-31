package com.skeinlink.core.mirror

import com.skeinlink.core.protocol.Message

class MirrorFeedbackWindow(
    private val direction: String,
) {
    private var startedAt: Long? = null
    private var frames = 0
    private var previousDropped = 0L

    fun receive(
        presentationTimeUs: Long,
        droppedTotal: Long,
        nowMillis: Long,
    ): Message.MirrorFeedback? {
        val start = startedAt ?: nowMillis.also { startedAt = it }
        frames++
        val interval = nowMillis - start
        if (interval < 1_000) return null
        val feedback =
            Message.MirrorFeedback(
                direction,
                presentationTimeUs,
                frames,
                (droppedTotal - previousDropped).coerceIn(0, frames.toLong()).toInt(),
                interval.coerceAtMost(10_000).toInt(),
            )
        frames = 0
        previousDropped = droppedTotal
        startedAt = nowMillis
        return feedback
    }
}
