package com.skeinlink.features.notifications

import android.annotation.SuppressLint
import android.content.Context
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.stringSetPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map

private val Context.notificationMirrorDataStore by preferencesDataStore(name = "notification_mirror")
private val ENABLED_KEY = booleanPreferencesKey("enabled")
private val DISABLED_PACKAGES_KEY = stringSetPreferencesKey("disabled_packages")

data class NotificationMirrorSettings(
    val enabled: Boolean = true,
    val disabledPackages: Set<String> = emptySet(),
)

class NotificationMirrorSettingsStore private constructor(
    context: Context,
) {
    private val appContext = context.applicationContext

    val settings: Flow<NotificationMirrorSettings> =
        appContext.notificationMirrorDataStore.data
            .map { preferences ->
                NotificationMirrorSettings(
                    enabled = preferences[ENABLED_KEY] ?: true,
                    disabledPackages = preferences[DISABLED_PACKAGES_KEY]?.toSet().orEmpty(),
                )
            }.distinctUntilChanged()

    suspend fun setEnabled(enabled: Boolean) {
        appContext.notificationMirrorDataStore.edit { it[ENABLED_KEY] = enabled }
    }

    suspend fun setPackagesAllowed(
        packages: Set<String>,
        allowed: Boolean,
    ) {
        appContext.notificationMirrorDataStore.edit { preferences ->
            val disabled = preferences[DISABLED_PACKAGES_KEY].orEmpty()
            preferences[DISABLED_PACKAGES_KEY] = if (allowed) disabled - packages else disabled + packages
        }
    }

    suspend fun setPackageAllowed(
        packageName: String,
        allowed: Boolean,
    ) {
        require(packageName.isNotBlank())
        appContext.notificationMirrorDataStore.edit { preferences ->
            val packages = preferences[DISABLED_PACKAGES_KEY]?.toMutableSet() ?: mutableSetOf()
            if (allowed) packages.remove(packageName) else packages.add(packageName)
            preferences[DISABLED_PACKAGES_KEY] = packages
        }
    }

    suspend fun replace(settings: NotificationMirrorSettings) {
        appContext.notificationMirrorDataStore.edit { preferences ->
            preferences[ENABLED_KEY] = settings.enabled
            preferences[DISABLED_PACKAGES_KEY] = settings.disabledPackages
        }
    }

    companion object {
        @SuppressLint("StaticFieldLeak")
        @Volatile
        private var instance: NotificationMirrorSettingsStore? = null

        fun getInstance(context: Context): NotificationMirrorSettingsStore =
            instance ?: synchronized(this) {
                instance ?: NotificationMirrorSettingsStore(context).also { instance = it }
            }
    }
}
