package com.skeinlink.app

import android.content.Context
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

internal enum class MediaImportMode(
    val wireValue: String,
) {
    ALL("all"),
    NEW("new"),
    ;

    companion object {
        fun fromWire(value: String?): MediaImportMode = entries.firstOrNull { it.wireValue == value } ?: NEW
    }
}

internal data class MediaImportSettings(
    val enabled: Boolean = false,
    val mode: MediaImportMode = MediaImportMode.NEW,
    val sinceMillis: Long = 0,
)

internal class MediaImportSettingsStore(
    context: Context,
) {
    private val preferences =
        context.applicationContext.getSharedPreferences("media_import_settings", Context.MODE_PRIVATE)
    private val mutableSettings =
        MutableStateFlow(
            MediaImportSettings(
                enabled = preferences.getBoolean("enabled", false),
                mode = MediaImportMode.fromWire(preferences.getString("mode", null)),
                sinceMillis = preferences.getLong("since_millis", 0),
            ),
        )
    val settings: StateFlow<MediaImportSettings> = mutableSettings.asStateFlow()

    fun setEnabled(enabled: Boolean) {
        val current = settings.value
        val since =
            if (enabled && !current.enabled && current.mode == MediaImportMode.NEW) {
                System.currentTimeMillis()
            } else {
                current.sinceMillis
            }
        update(current.copy(enabled = enabled, sinceMillis = since))
    }

    fun setMode(mode: MediaImportMode) {
        val current = settings.value
        val since =
            if (mode == MediaImportMode.NEW && current.mode != mode) {
                System.currentTimeMillis()
            } else {
                current.sinceMillis
            }
        update(current.copy(mode = mode, sinceMillis = since))
    }

    fun applyRemote(
        enabled: Boolean,
        mode: MediaImportMode,
        sinceMillis: Long,
    ) {
        update(MediaImportSettings(enabled, mode, sinceMillis.coerceAtLeast(0)))
    }

    private fun update(value: MediaImportSettings) {
        if (value == settings.value) return
        preferences
            .edit()
            .putBoolean("enabled", value.enabled)
            .putString("mode", value.mode.wireValue)
            .putLong("since_millis", value.sinceMillis)
            .apply()
        mutableSettings.value = value
    }

    companion object {
        @Volatile private var instance: MediaImportSettingsStore? = null

        fun getInstance(context: Context): MediaImportSettingsStore =
            instance ?: synchronized(this) {
                instance ?: MediaImportSettingsStore(context).also { instance = it }
            }
    }
}
