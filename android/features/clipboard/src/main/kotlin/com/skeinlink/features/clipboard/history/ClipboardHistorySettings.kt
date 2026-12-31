package com.skeinlink.features.clipboard.history

import android.content.Context
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.intPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.map

val ALLOWED_HISTORY_LIMITS = listOf(10, 20, 50)
const val DEFAULT_HISTORY_LIMIT = 20

private val Context.clipboardSettingsDataStore by preferencesDataStore(name = "clipboard_settings")
private val HISTORY_LIMIT_KEY = intPreferencesKey("history_limit")

class ClipboardHistorySettings(
    private val context: Context,
) {
    val limitFlow: Flow<Int> =
        context.clipboardSettingsDataStore.data.map { prefs ->
            prefs[HISTORY_LIMIT_KEY]?.takeIf { it in ALLOWED_HISTORY_LIMITS } ?: DEFAULT_HISTORY_LIMIT
        }

    suspend fun setLimit(limit: Int) {
        require(
            limit in ALLOWED_HISTORY_LIMITS,
        ) { "Unsupported history limit: $limit (allowed: $ALLOWED_HISTORY_LIMITS)" }
        context.clipboardSettingsDataStore.edit { it[HISTORY_LIMIT_KEY] = limit }
    }
}
