package com.skeinlink.app

import com.skeinlink.core.transport.ConnectionState
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

internal sealed interface HotspotStatus {
    data object Idle : HotspotStatus

    data object Requesting : HotspotStatus

    data object AwaitingConnection : HotspotStatus

    data object Active : HotspotStatus

    data class Failed(
        val reason: String,
    ) : HotspotStatus
}

internal object HotspotStateHolder {
    private val mutable = MutableStateFlow<HotspotStatus>(HotspotStatus.Idle)
    val status: StateFlow<HotspotStatus> = mutable.asStateFlow()

    fun set(value: HotspotStatus) {
        mutable.value = value
    }

    fun onSettingsOpening() {
        if (mutable.value != HotspotStatus.Active) {
            mutable.value = HotspotStatus.Requesting
        }
    }

    fun onSettingsResult(error: String?) {
        if (mutable.value != HotspotStatus.Active) {
            mutable.value = error?.let(HotspotStatus::Failed) ?: HotspotStatus.AwaitingConnection
        }
    }

    fun onLanConnectionStateChanged(
        state: ConnectionState,
        wifiTetheringActive: Boolean?,
    ) {
        val previous = mutable.value
        val hasHotspotSession =
            previous == HotspotStatus.Requesting ||
                previous == HotspotStatus.AwaitingConnection ||
                previous == HotspotStatus.Active
        mutable.value =
            when {
                state == ConnectionState.CONNECTED &&
                    wifiTetheringActive == true &&
                    previous in listOf(HotspotStatus.Requesting, HotspotStatus.AwaitingConnection) ->
                    HotspotStatus.Active
                wifiTetheringActive == false && hasHotspotSession ->
                    HotspotStatus.Idle
                state == ConnectionState.DISCONNECTED && previous == HotspotStatus.Active ->
                    HotspotStatus.Idle
                else -> previous
            }
    }
}
