package com.skeinlink.features.files

import java.util.Locale

internal fun formatFileSize(bytes: Long): String {
    if (bytes < 1_024) return "$bytes B"
    val units = arrayOf("KB", "MB", "GB", "TB")
    var value = bytes.toDouble()
    var unitIndex = -1
    do {
        value /= 1_024.0
        unitIndex++
    } while (value >= 1_024 && unitIndex < units.lastIndex)
    return String.format(Locale.getDefault(), if (value >= 10) "%.0f %s" else "%.1f %s", value, units[unitIndex])
}
