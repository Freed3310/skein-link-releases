package com.skeinlink.app

import android.app.Activity
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.util.Log
import com.skeinlink.identity.AndroidKeystoreIdentityProvider
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

class ProjectionSetupReceiver : BroadcastReceiver() {
    override fun onReceive(
        context: Context,
        intent: Intent,
    ) {
        if (intent.action != ACTION_CHECK) return
        val result = goAsync()
        CoroutineScope(Dispatchers.IO).launch {
            runCatching {
                AndroidKeystoreIdentityProvider()
                    .getCertificateFingerprint()
                    .joinToString("") { "%02x".format(it) }
            }.onSuccess { fingerprint ->
                result.resultCode = Activity.RESULT_OK
                result.resultData = fingerprint
            }.onFailure { error ->
                Log.w("SkeinLinkProjection", "Cannot verify projection setup identity", error)
            }
            result.finish()
        }
    }

    companion object {
        const val ACTION_CHECK = "com.skeinlink.app.action.CHECK_PROJECTION_SETUP"
    }
}
