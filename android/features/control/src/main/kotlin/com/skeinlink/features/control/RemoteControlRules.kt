package com.skeinlink.features.control

import kotlin.math.roundToInt

const val REMOTE_CONTROL_COORDINATE_MAX = 10_000

private const val TAP_MIN_DURATION_MS = 50
private const val SWIPE_MIN_DURATION_MS = 80
private const val GESTURE_MAX_DURATION_MS = 2_000

internal fun isFieldShowingHint(
    flag: Boolean,
    text: String?,
    hint: String?,
): Boolean = flag || (!hint.isNullOrEmpty() && text == hint)

internal fun remoteGestureDurationMs(
    action: String,
    requestedMs: Int,
): Long {
    val minDuration = if (action == "tap") TAP_MIN_DURATION_MS else SWIPE_MIN_DURATION_MS
    return requestedMs.coerceIn(minDuration, GESTURE_MAX_DURATION_MS).toLong()
}

internal fun normalizedRemoteCoordinate(
    value: Int,
    dimension: Int,
): Float {
    if (dimension <= 1) return 0f
    val normalized = value.coerceIn(0, REMOTE_CONTROL_COORDINATE_MAX).toFloat()
    return (normalized / REMOTE_CONTROL_COORDINATE_MAX * (dimension - 1)).roundToInt().toFloat()
}

internal fun updatedRemoteText(
    currentText: String,
    selectionStart: Int,
    selectionEnd: Int,
    action: String,
    insertedText: String,
): String? {
    val start = selectionStart.takeIf { it >= 0 }?.coerceIn(0, currentText.length) ?: currentText.length
    val end = selectionEnd.takeIf { it >= 0 }?.coerceIn(start, currentText.length) ?: start
    return when (action) {
        "text" -> currentText.replaceRange(start, end, insertedText)
        "delete_backward" -> {
            if (start != end) {
                currentText.removeRange(start, end)
            } else if (start > 0) {
                currentText.removeRange(previousCodePointStart(currentText, start), start)
            } else {
                currentText
            }
        }
        "delete_forward" -> {
            if (start != end) {
                currentText.removeRange(start, end)
            } else if (end < currentText.length) {
                val deleteEnd = currentText.offsetByCodePoints(end, 1)
                currentText.removeRange(end, deleteEnd)
            } else {
                currentText
            }
        }
        else -> null
    }
}

private fun previousCodePointStart(
    text: String,
    end: Int,
): Int =
    if (end >= 2 && text[end - 1].isLowSurrogate() && text[end - 2].isHighSurrogate()) {
        end - 2
    } else {
        end - 1
    }
