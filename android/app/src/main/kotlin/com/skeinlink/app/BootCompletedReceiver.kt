package com.skeinlink.app

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.util.Log
import com.skeinlink.features.pairing.PairedDeviceDataStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import java.io.IOException

class BootCompletedReceiver : BroadcastReceiver() {
    override fun onReceive(
        context: Context,
        intent: Intent,
    ) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED) return
        val pending = goAsync()
        CoroutineScope(Dispatchers.IO).launch {
            try {
                restorePairedConnection(context.applicationContext)
            } catch (error: IOException) {
                Log.e(TAG, "Could not read pairing after boot", error)
            } catch (error: SecurityException) {
                Log.e(TAG, "Connection restart after boot denied", error)
            } catch (error: IllegalStateException) {
                Log.e(TAG, "Connection restart after boot unavailable", error)
            } finally {
                pending.finish()
            }
        }
    }

    companion object {
        private const val TAG = "BootCompletedReceiver"

        internal suspend fun restorePairedConnection(context: Context) {
            val device = PairedDeviceDataStore(context).load() ?: return
            if (!ConnectionBootState.shouldRestore(context)) {
                Log.i(TAG, "Ignoring boot delivery without a new connection boot")
                return
            }
            ConnectionService.start(context, device.name)
            Log.i(TAG, "Restored paired connection service after boot")
        }
    }
}
