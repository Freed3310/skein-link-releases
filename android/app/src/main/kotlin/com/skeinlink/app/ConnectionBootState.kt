package com.skeinlink.app

import android.content.Context
import android.provider.Settings
import android.util.Log

internal object ConnectionBootState {
    private const val PREFS = "connection_boot"
    private const val STARTED_BOOT_COUNT = "started_boot_count"

    fun shouldRestore(context: Context): Boolean {
        val bootCount = Settings.Global.getInt(context.contentResolver, Settings.Global.BOOT_COUNT, -1)
        return bootCount >= 0 &&
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getInt(STARTED_BOOT_COUNT, -1) != bootCount
    }

    fun recordStarted(context: Context) {
        val bootCount = Settings.Global.getInt(context.contentResolver, Settings.Global.BOOT_COUNT, -1)
        if (bootCount < 0) return
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        if (prefs.getInt(STARTED_BOOT_COUNT, -1) == bootCount) return
        if (!prefs.edit().putInt(STARTED_BOOT_COUNT, bootCount).commit()) {
            Log.w("ConnectionBootState", "Could not persist the connection boot marker")
        }
    }
}
