package com.skeinlink.core.mirror

import com.skeinlink.core.protocol.Message

class AdaptiveMirrorQuality(
    private val direction: String,
    initialBitRate: Int,
    maximumBitRate: Int,
) {
    private val levels =
        listOf(250_000, 450_000, 700_000, 1_200_000, 2_500_000, 4_000_000, 6_000_000, 8_000_000)
            .filter { it <= maximumBitRate }
    private var level = levels.indexOfLast { it <= initialBitRate }.coerceAtLeast(0)
    private val sent = LinkedHashMap<Long, Long>()
    private var lastFeedbackAt: Long? = null
    private var firstSentAt: Long? = null
    private var lastAcknowledgedPts = Long.MIN_VALUE
    private var lastAdjustmentAt = Long.MIN_VALUE
    private var healthyReports = 0
    private var healthySince: Long? = null
    private var minimumAge: Long? = null
    private var smoothedAge: Double? = null

    init {
        require(levels.isNotEmpty())
    }

    @Synchronized
    fun recordSent(
        presentationTimeUs: Long,
        nowMillis: Long,
    ) {
        if (firstSentAt == null) firstSentAt = nowMillis
        sent[presentationTimeUs] = nowMillis
        if (sent.size > 180) sent.remove(sent.keys.first())
    }

    @Synchronized
    fun accept(
        feedback: Message.MirrorFeedback,
        nowMillis: Long,
    ): Boolean {
        val sentAt = sent[feedback.presentationTimeUs]
        if (!isValid(feedback) || sentAt == null || nowMillis < sentAt) return false
        val age = nowMillis - sentAt
        lastAcknowledgedPts = feedback.presentationTimeUs
        lastFeedbackAt = nowMillis
        sent.keys.removeAll { it <= feedback.presentationTimeUs }
        minimumAge = minOf(minimumAge ?: age, age)
        val averageAge = (smoothedAge ?: age.toDouble()) * 0.8 + age * 0.2
        smoothedAge = averageAge
        val queuedMillis = (averageAge - (minimumAge ?: 0)).toLong().coerceAtLeast(0)
        val excessAge = (age - (minimumAge ?: age)).coerceAtLeast(0)
        updateLevel(excessAge, queuedMillis, feedback.droppedFrames.toDouble() / feedback.receivedFrames, nowMillis)
        return true
    }

    private fun isValid(feedback: Message.MirrorFeedback): Boolean =
        feedback.direction == direction &&
            feedback.presentationTimeUs > lastAcknowledgedPts &&
            feedback.intervalMillis in 200..10_000 &&
            validCounts(feedback)

    private fun validCounts(feedback: Message.MirrorFeedback): Boolean =
        feedback.receivedFrames in 1..1_000 && feedback.droppedFrames in 0..feedback.receivedFrames

    private fun updateLevel(
        excessAge: Long,
        queuedMillis: Long,
        loss: Double,
        nowMillis: Long,
    ) {
        when {
            excessAge > 1_500 || queuedMillis > 600 || loss >= 0.08 -> {
                healthyReports = 0
                healthySince = null
                if (canAdjust(nowMillis, 2_000)) {
                    level = (level - if (excessAge > 2_500 || loss >= 0.3) 2 else 1).coerceAtLeast(0)
                    lastAdjustmentAt = nowMillis
                }
            }
            queuedMillis < 450 && excessAge < 1_000 && loss < 0.02 -> recover(nowMillis)
            else -> {
                healthyReports = 0
                healthySince = null
            }
        }
    }

    private fun recover(nowMillis: Long) {
        if (healthySince == null) healthySince = nowMillis
        healthyReports++
        val stableMillis = nowMillis - (healthySince ?: nowMillis)
        if (healthyReports >= 8 && stableMillis >= 7_000 && canAdjust(nowMillis, 10_000)) {
            level = (level + 1).coerceAtMost(levels.lastIndex)
            healthyReports = 0
            healthySince = nowMillis
            lastAdjustmentAt = nowMillis
        }
    }

    @Synchronized
    fun bitRate(nowMillis: Long): Int {
        val lastReport = lastFeedbackAt ?: firstSentAt
        if (lastReport != null && nowMillis - lastReport > 3_000 && canAdjust(nowMillis, 3_000)) {
            level = (level - 1).coerceAtLeast(0)
            healthyReports = 0
            healthySince = null
            lastAdjustmentAt = nowMillis
        }
        return levels[level]
    }

    @Synchronized
    fun congested(nowMillis: Long) {
        healthyReports = 0
        healthySince = null
        if (canAdjust(nowMillis, 2_000)) {
            level = (level - 1).coerceAtLeast(0)
            lastAdjustmentAt = nowMillis
        }
    }

    private fun canAdjust(
        nowMillis: Long,
        interval: Long,
    ): Boolean = lastAdjustmentAt == Long.MIN_VALUE || nowMillis - lastAdjustmentAt >= interval
}
