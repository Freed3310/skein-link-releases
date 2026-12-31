package com.skeinlink.app

import android.content.Context
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

class ReminderSyncSettingsStore private constructor(
    context: Context,
) {
    private val preferences = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
    private val mutableEnabled = MutableStateFlow(preferences.getBoolean(ENABLED, false))
    val enabled: StateFlow<Boolean> = mutableEnabled

    fun setEnabled(enabled: Boolean) {
        preferences.edit().putBoolean(ENABLED, enabled).apply()
        mutableEnabled.value = enabled
    }

    companion object {
        private const val PREFS = "reminder_sync_settings"
        private const val ENABLED = "reminder_sync_enabled"

        @Volatile private var instance: ReminderSyncSettingsStore? = null

        fun getInstance(context: Context): ReminderSyncSettingsStore =
            instance ?: synchronized(this) {
                instance ?: ReminderSyncSettingsStore(context.applicationContext).also { instance = it }
            }
    }
}
