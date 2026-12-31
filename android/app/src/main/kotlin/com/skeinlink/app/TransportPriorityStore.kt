package com.skeinlink.app

import android.content.Context
import android.content.SharedPreferences
import androidx.core.content.edit
import com.skeinlink.core.protocol.TransportPriority
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

private const val PREFS_NAME = "transport_preference"
private const val LEGACY_KEY_PREFERENCE = "preference"
private const val KEY_ORDER = "priority_order"
private const val KEY_AUTO_HOTSPOT = "auto_hotspot_when_no_lan"
private const val KEY_CLOUD_FALLBACK = "cloud_fallback_enabled"
private const val RELAY_ADDRESS_KEY = "relay_address"
private const val RELAY_UPDATED_AT_KEY = "relay_updated_at"

private const val KEY_DEFAULT_MIGRATED = "default_migrated_usb_first"

object TransportPriorityStore {
    private val mutableOrder = MutableStateFlow(TransportPriority.DEFAULT)
    val order: StateFlow<List<String>> = mutableOrder.asStateFlow()

    private val mutableAutoHotspot = MutableStateFlow(false)
    val autoHotspotWhenNoLan: StateFlow<Boolean> = mutableAutoHotspot.asStateFlow()

    private val mutableCloudFallbackEnabled = MutableStateFlow(true)
    val cloudFallbackEnabled: StateFlow<Boolean> = mutableCloudFallbackEnabled.asStateFlow()

    private val mutableRelaySetting = MutableStateFlow<RelaySetting?>(null)
    internal val relaySetting: StateFlow<RelaySetting?> = mutableRelaySetting.asStateFlow()

    private val mutableHintDismissed = MutableStateFlow(false)
    val hotspotHintDismissed: StateFlow<Boolean> = mutableHintDismissed.asStateFlow()

    fun dismissHotspotHint() {
        mutableHintDismissed.value = true
    }

    fun load(context: Context) {
        val prefs = prefs(context)
        val decision =
            resolveOnLoad(
                stored = prefs.getString(KEY_ORDER, null)?.split(',')?.filter(String::isNotBlank),
                alreadyMigrated = prefs.getBoolean(KEY_DEFAULT_MIGRATED, false),
                legacyPreference = prefs.getString(LEGACY_KEY_PREFERENCE, null),
            )
        if (decision.persist) {
            prefs.edit {
                putString(KEY_ORDER, decision.order.joinToString(","))
                putBoolean(KEY_DEFAULT_MIGRATED, true)
            }
        }
        mutableOrder.value = decision.order
        mutableCloudFallbackEnabled.value = prefs.getBoolean(KEY_CLOUD_FALLBACK, true)
        mutableRelaySetting.value =
            prefs.getString(RELAY_ADDRESS_KEY, null)?.let(::relayAddress)?.let { address ->
                RelaySetting(address, prefs.getLong(RELAY_UPDATED_AT_KEY, 0L))
            }
        mutableAutoHotspot.value = false
        if (prefs.getBoolean(KEY_AUTO_HOTSPOT, false)) {
            prefs.edit { putBoolean(KEY_AUTO_HOTSPOT, false) }
        }
    }

    internal data class LoadDecision(
        val order: List<String>,
        val persist: Boolean,
    )

    internal fun resolveOnLoad(
        stored: List<String>?,
        alreadyMigrated: Boolean,
        legacyPreference: String?,
    ): LoadDecision =
        when {
            stored == null ->
                LoadDecision(TransportPriority.fromLegacyPreference(legacyPreference), persist = true)
            alreadyMigrated -> LoadDecision(TransportPriority.normalize(stored), persist = false)
            else -> LoadDecision(TransportPriority.migrateDefault(stored), persist = true)
        }

    fun setOrder(
        context: Context,
        newOrder: List<String>,
    ) {
        val normalized = TransportPriority.normalize(newOrder)
        mutableOrder.value = normalized
        prefs(context).edit { putString(KEY_ORDER, normalized.joinToString(",")) }
        if (!TransportPriority.asksAboutAutoHotspot(normalized) && mutableAutoHotspot.value) {
            setAutoHotspot(context, false)
        }
    }

    fun setAutoHotspot(
        context: Context,
        @Suppress("UNUSED_PARAMETER") enabled: Boolean,
    ) {
        mutableAutoHotspot.value = false
        prefs(context).edit { putBoolean(KEY_AUTO_HOTSPOT, false) }
    }

    fun setCloudFallbackEnabled(
        context: Context,
        enabled: Boolean,
    ) {
        if (mutableCloudFallbackEnabled.value == enabled) return
        mutableCloudFallbackEnabled.value = enabled
        prefs(context).edit { putBoolean(KEY_CLOUD_FALLBACK, enabled) }
    }

    @Synchronized
    internal fun setRelayAddress(
        context: Context,
        value: String,
    ) {
        val normalized = relayAddress(value) ?: return
        val current = mutableRelaySetting.value
        if (normalized == current?.address) return
        val next = maxOf(System.currentTimeMillis(), (current?.updatedAt ?: 0L) + 1L)
        val setting = RelaySetting(normalized, next)
        prefs(context).writeRelaySetting(setting)
        mutableRelaySetting.value = setting
    }

    @Synchronized
    internal fun applyRemoteRelay(
        context: Context,
        address: String?,
        updatedAt: Long?,
    ): Boolean {
        val incoming = receiveRelaySetting(address, updatedAt, mutableRelaySetting.value) ?: return false
        val changed = incoming.address != mutableRelaySetting.value?.address
        prefs(context).writeRelaySetting(incoming)
        mutableRelaySetting.value = incoming
        return changed
    }

    fun prefers(
        first: String,
        second: String,
    ): Boolean {
        val normalized = TransportPriority.normalize(mutableOrder.value)
        return normalized.indexOf(first) < normalized.indexOf(second)
    }

    val asksAboutAutoHotspot: Boolean
        get() = TransportPriority.asksAboutAutoHotspot(mutableOrder.value)

    private fun prefs(context: Context) =
        context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
}

private fun SharedPreferences.writeRelaySetting(setting: RelaySetting) {
    edit {
        putString(RELAY_ADDRESS_KEY, setting.address)
        putLong(RELAY_UPDATED_AT_KEY, setting.updatedAt)
    }
}
