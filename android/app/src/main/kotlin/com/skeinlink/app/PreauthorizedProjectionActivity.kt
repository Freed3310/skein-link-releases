package com.skeinlink.app

import android.app.Activity
import android.app.NotificationManager
import android.content.Intent
import android.media.projection.MediaProjectionConfig
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Bundle
import android.util.Log
import androidx.activity.ComponentActivity
import androidx.activity.result.contract.ActivityResultContracts
import androidx.lifecycle.lifecycleScope
import com.skeinlink.features.mirror.ScreenMirrorController
import com.skeinlink.features.pairing.PairedDeviceDataStore
import kotlinx.coroutines.launch

class PreauthorizedProjectionActivity : ComponentActivity() {
    private var token = ""
    private var completed = false
    private val permission =
        registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
            val data = result.data
            if (result.resultCode != Activity.RESULT_OK || data == null) {
                finishRequest(false)
            } else {
                startCapture(data)
            }
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        token = intent.getStringExtra(PreauthorizedProjectionRequest.EXTRA_TOKEN).orEmpty()
        if (!PreauthorizedProjectionRequest.claim(token) || !PreauthorizedProjectionRequest.allowed(this)) {
            finishRequest(false)
            return
        }
        if (savedInstanceState == null) {
            val manager = getSystemService(MediaProjectionManager::class.java)
            val captureIntent =
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                    manager.createScreenCaptureIntent(MediaProjectionConfig.createConfigForDefaultDisplay())
                } else {
                    manager.createScreenCaptureIntent()
                }
            runCatching { permission.launch(captureIntent) }
                .onFailure {
                    Log.w("SkeinLinkProjection", "Preauthorized projection request failed", it)
                    finishRequest(false)
                }
        }
    }

    private fun startCapture(data: Intent) {
        lifecycleScope.launch {
            val started =
                runCatching {
                    val device = PairedDeviceDataStore(applicationContext).load()
                    if (device == null ||
                        !PreauthorizedProjectionRequest.allowed(this@PreauthorizedProjectionActivity)
                    ) {
                        false
                    } else {
                        if (!PreauthorizedProjectionRequest.captureActive()) {
                            ScreenMirrorController.start(
                                this@PreauthorizedProjectionActivity,
                                Activity.RESULT_OK,
                                data,
                                device,
                            )
                        }
                        true
                    }
                }.onFailure {
                    Log.w("SkeinLinkProjection", "Preauthorized projection start failed", it)
                }.getOrDefault(false)
            finishRequest(started)
        }
    }

    private fun finishRequest(started: Boolean) {
        completed = true
        if (started) getSystemService(NotificationManager::class.java).cancel(MIRROR_REQUEST_NOTIFICATION_ID)
        PreauthorizedProjectionRequest.complete(token, started)
        finish()
    }

    override fun onDestroy() {
        if (!isChangingConfigurations && !completed) PreauthorizedProjectionRequest.complete(token, false)
        super.onDestroy()
    }
}
