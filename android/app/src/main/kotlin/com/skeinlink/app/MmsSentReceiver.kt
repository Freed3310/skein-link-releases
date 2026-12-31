package com.skeinlink.app

import android.app.Activity
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.util.Log
import java.io.File

class MmsSentReceiver : BroadcastReceiver() {
    override fun onReceive(
        context: Context,
        intent: Intent,
    ) {
        intent.getStringExtra(EXTRA_PDU_PATH)?.let { File(it).delete() }
        if (resultCode == Activity.RESULT_OK) {
            Log.i(TAG, "MMS accepted by carrier service")
        } else {
            Log.w(TAG, "MMS carrier service failed: resultCode=$resultCode extras=${intent.extras?.keySet()}")
        }
    }

    private companion object {
        const val TAG = "PersonalMessages"
        const val EXTRA_PDU_PATH = "pduPath"
    }
}
