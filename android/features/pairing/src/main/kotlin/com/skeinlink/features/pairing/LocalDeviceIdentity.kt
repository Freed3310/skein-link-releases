package com.skeinlink.features.pairing

import android.content.Context
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import java.util.UUID

private val Context.deviceIdentityDataStore by preferencesDataStore(name = "device_identity")
private val DEVICE_ID_KEY = stringPreferencesKey("device_id")

class LocalDeviceIdentity(
    private val context: Context,
    private val idGenerator: () -> String = { UUID.randomUUID().toString() },
) {
    suspend fun getOrCreateId(): String {
        val store = context.applicationContext.deviceIdentityDataStore
        var resolvedId: String? = null
        store.edit { preferences ->
            resolvedId =
                preferences[DEVICE_ID_KEY]
                    ?: idGenerator().also { preferences[DEVICE_ID_KEY] = it }
        }
        return checkNotNull(resolvedId)
    }

    companion object {
        internal suspend fun clearForTesting(context: Context) {
            context.applicationContext.deviceIdentityDataStore.edit { it.remove(DEVICE_ID_KEY) }
        }
    }
}
