package com.skeinlink.features.clipboard

import android.annotation.SuppressLint
import android.content.Context
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.preferencesDataStore
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map

private val Context.clipboardSyncDataStore by preferencesDataStore(name = "clipboard_sync_settings")
private val ENABLED_KEY = booleanPreferencesKey("enabled")

class ClipboardSyncSettingsStore private constructor(
    context: Context,
) {
    private val appContext = context.applicationContext

    val enabled: Flow<Boolean> =
        appContext.clipboardSyncDataStore.data
            .map { it[ENABLED_KEY] ?: true }
            .distinctUntilChanged()

    suspend fun setEnabled(enabled: Boolean) {
        appContext.clipboardSyncDataStore.edit { it[ENABLED_KEY] = enabled }
    }

    companion object {
        @SuppressLint("StaticFieldLeak")
        @Volatile
        private var instance: ClipboardSyncSettingsStore? = null

        fun getInstance(context: Context): ClipboardSyncSettingsStore =
            instance ?: synchronized(this) {
                instance ?: ClipboardSyncSettingsStore(context).also { instance = it }
            }
    }
}
