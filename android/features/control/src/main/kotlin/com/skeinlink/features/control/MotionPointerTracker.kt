package com.skeinlink.features.control

import kotlin.math.abs
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.roundToInt
import kotlin.math.sin
import kotlin.math.sqrt

private const val PIXELS_PER_RADIAN = 1_200.0
private const val DEAD_ZONE_RADIANS_PER_SECOND = 0.015
private const val SMOOTHING_SECONDS = 0.035
private const val SEND_INTERVAL_NS = 16_666_667L
private const val MAX_SAMPLE_GAP_NS = 150_000_000L

internal class MotionPointerTracker {
    private var previous: PointerAim? = null
    private var previousTime = 0L
    private var previousRotation = 0
    private var lastSendTime = 0L
    private var velocityX = 0.0
    private var velocityY = 0.0
    private var pendingX = 0.0
    private var pendingY = 0.0

    fun reset() {
        previous = null
        velocityX = 0.0
        velocityY = 0.0
        pendingX = 0.0
        pendingY = 0.0
    }

    fun update(
        orientation: PointerQuaternion,
        timestamp: Long,
        screenRotation: Int,
        sensitivity: Double = 1.0,
    ): PointerDelta? {
        val aim = orientation.topEdgeAim()
        if (aim == null) {
            reset()
            return null
        }
        val old = previous
        val elapsed = timestamp - previousTime
        val needsBaseline =
            old == null || elapsed <= 0 || elapsed > MAX_SAMPLE_GAP_NS || screenRotation != previousRotation
        if (needsBaseline) reset()
        previous = aim
        previousTime = timestamp
        previousRotation = screenRotation
        if (needsBaseline) {
            lastSendTime = timestamp
        } else {
            val yaw = aim.azimuth - old.azimuth
            val horizontal = atan2(sin(yaw), cos(yaw))
            val vertical = aim.elevation - old.elevation
            val seconds = elapsed / 1_000_000_000.0
            val alpha = 1.0 - exp(-seconds / SMOOTHING_SECONDS)
            velocityX += (horizontal / seconds - velocityX) * alpha
            velocityY += (-vertical / seconds - velocityY) * alpha
            pendingX += deadZone(velocityX) * seconds * PIXELS_PER_RADIAN * sensitivity
            pendingY += deadZone(velocityY) * seconds * PIXELS_PER_RADIAN * sensitivity
        }
        return emitDelta(timestamp)
    }

    private fun emitDelta(timestamp: Long): PointerDelta? {
        if (timestamp - lastSendTime < SEND_INTERVAL_NS) return null
        lastSendTime = timestamp
        val dx = pendingX.roundToInt()
        val dy = pendingY.roundToInt()
        pendingX -= dx
        pendingY -= dy
        return if (dx == 0 && dy == 0) null else PointerDelta(dx, dy)
    }
}

internal data class PointerDelta(
    val x: Int,
    val y: Int,
)

internal data class PointerQuaternion(
    val w: Double,
    val x: Double,
    val y: Double,
    val z: Double,
) {
    fun conjugate(): PointerQuaternion = copy(x = -x, y = -y, z = -z)

    operator fun times(other: PointerQuaternion): PointerQuaternion =
        PointerQuaternion(
            w * other.w - x * other.x - y * other.y - z * other.z,
            w * other.x + x * other.w + y * other.z - z * other.y,
            w * other.y - x * other.z + y * other.w + z * other.x,
            w * other.z + x * other.y - y * other.x + z * other.w,
        )

    fun topEdgeAim(): PointerAim? {
        val forward = this * PointerQuaternion(0.0, 0.0, 1.0, 0.0) * conjugate()
        val horizontal = sqrt(forward.x * forward.x + forward.y * forward.y)
        if (horizontal < 0.1) return null
        return PointerAim(atan2(forward.x, forward.y), atan2(forward.z, horizontal))
    }
}

internal data class PointerAim(
    val azimuth: Double,
    val elevation: Double,
)

private fun deadZone(value: Double): Double = if (abs(value) < DEAD_ZONE_RADIANS_PER_SECOND) 0.0 else value
