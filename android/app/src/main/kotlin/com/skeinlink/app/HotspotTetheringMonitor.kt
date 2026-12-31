package com.skeinlink.app

import android.content.Context
import android.net.TetheringInterface
import android.net.TetheringManager
import android.os.Build
import android.util.Log
import androidx.annotation.RequiresApi
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

private const val TAG = "HotspotTethering"

internal class HotspotTetheringMonitor(
    private val context: Context,
) {
    private val mutableActive = MutableStateFlow<Boolean?>(null)
    val active: StateFlow<Boolean?> = mutableActive.asStateFlow()

    private var registration: Registration? = null

    fun start() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.BAKLAVA) {
            registration = Api36Registration(context, mutableActive).also(Api36Registration::start)
        }
    }

    fun stop() {
        registration?.stop()
        registration = null
        mutableActive.value = null
    }

    private fun interface Registration {
        fun stop()
    }

    @RequiresApi(Build.VERSION_CODES.BAKLAVA)
    private class Api36Registration(
        context: Context,
        private val active: MutableStateFlow<Boolean?>,
    ) : Registration {
        private val manager = context.getSystemService(TetheringManager::class.java)
        private val executor = context.mainExecutor
        private val callback =
            object : TetheringManager.TetheringEventCallback {
                override fun onTetheredInterfacesChanged(interfaces: Set<TetheringInterface>) {
                    val wifiActive = interfaces.any { it.type == TetheringManager.TETHERING_WIFI }
                    Log.i(TAG, "Wi-Fi tethering active=$wifiActive")
                    active.value = wifiActive
                }
            }

        fun start() {
            manager.registerTetheringEventCallback(executor, callback)
        }

        override fun stop() {
            manager.unregisterTetheringEventCallback(callback)
        }
    }
}
