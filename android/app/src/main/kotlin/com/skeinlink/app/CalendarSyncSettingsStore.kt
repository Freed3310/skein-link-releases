package com.skeinlink.app

import android.content.Context
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

class CalendarSyncSettingsStore private constructor(
    context: Context,
) {
    private val preferences = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
    private val mutableEnabled = MutableStateFlow(preferences.getBoolean(ENABLED, false))
    val enabled: StateFlow<Boolean> = mutableEnabled

    private val mutableIntervalMinutes =
        MutableStateFlow(preferences.getInt(INTERVAL_MINUTES, DEFAULT_INTERVAL_MINUTES))

    val intervalMinutes: StateFlow<Int> = mutableIntervalMinutes

    fun setEnabled(enabled: Boolean) {
        preferences.edit().putBoolean(ENABLED, enabled).apply()
        mutableEnabled.value = enabled
    }

    fun setIntervalMinutes(minutes: Int) {
        if (minutes !in ALLOWED_INTERVAL_MINUTES) return
        preferences.edit().putInt(INTERVAL_MINUTES, minutes).apply()
        mutableIntervalMinutes.value = minutes
    }

    companion object {
        private const val PREFS = "calendar_sync_settings"
        private const val ENABLED = "calendar_sync_enabled"
        private const val INTERVAL_MINUTES = "calendar_sync_interval_minutes"

        const val DEFAULT_INTERVAL_MINUTES = 5

        val ALLOWED_INTERVAL_MINUTES = listOf(1, 5, 15, 30, 60)

        @Volatile private var instance: CalendarSyncSettingsStore? = null

        fun getInstance(context: Context): CalendarSyncSettingsStore =
            instance ?: synchronized(this) {
                instance ?: CalendarSyncSettingsStore(context.applicationContext).also { instance = it }
            }
    }
}

object CalendarSyncSchedule {
    private val mutableNextSyncAt = MutableStateFlow(0L)
    val nextSyncAt: StateFlow<Long> = mutableNextSyncAt

    fun setNextSyncAt(epochMillis: Long) {
        mutableNextSyncAt.value = epochMillis.coerceAtLeast(0L)
    }

    fun clear() {
        mutableNextSyncAt.value = 0L
    }
}
