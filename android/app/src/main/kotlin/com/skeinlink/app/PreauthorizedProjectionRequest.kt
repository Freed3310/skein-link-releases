package com.skeinlink.app

import android.app.AppOpsManager
import android.content.Context
import android.content.Intent
import android.os.Handler
import android.os.Looper
import android.os.Process
import android.util.Log
import com.skeinlink.features.control.RemoteControlDispatcher
import com.skeinlink.features.mirror.ScreenMirrorController
import com.skeinlink.features.mirror.ScreenMirrorStage
import java.util.UUID

internal object PreauthorizedProjectionRequest {
    const val EXTRA_TOKEN = "com.skeinlink.app.extra.PROJECTION_REQUEST"
    private const val LAUNCH_TIMEOUT_MS = 3000L
    private val handler = Handler(Looper.getMainLooper())
    private var pending: Pending? = null

    private data class Pending(
        val token: String,
        val fallback: () -> Unit,
        val timeout: Runnable,
    )

    fun start(
        context: Context,
        fallback: () -> Unit,
    ) {
        handler.post {
            if (pending != null || captureActive()) return@post
            if (!allowed(context)) {
                fallback()
                return@post
            }
            val token = UUID.randomUUID().toString()
            val timeout = Runnable { complete(token, false) }
            pending = Pending(token, fallback, timeout)
            handler.postDelayed(timeout, LAUNCH_TIMEOUT_MS)
            val intent =
                Intent(context, PreauthorizedProjectionActivity::class.java)
                    .putExtra(EXTRA_TOKEN, token)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            RemoteControlDispatcher.launchProjectionActivity(intent) { launched ->
                if (!launched) complete(token, false)
            }
        }
    }

    fun claim(token: String): Boolean {
        val request = pending?.takeIf { it.token == token } ?: return false
        handler.removeCallbacks(request.timeout)
        return true
    }

    fun complete(
        token: String,
        started: Boolean,
    ) {
        val request = pending?.takeIf { it.token == token } ?: return
        handler.removeCallbacks(request.timeout)
        pending = null
        if (!started) request.fallback()
    }

    fun allowed(context: Context): Boolean {
        val mode =
            runCatching {
                context
                    .getSystemService(AppOpsManager::class.java)
                    .checkOpNoThrow("android:project_media", Process.myUid(), context.packageName)
            }.getOrElse {
                Log.w("SkeinLinkProjection", "Cannot check preauthorized capture", it)
                AppOpsManager.MODE_ERRORED
            }
        return mode == AppOpsManager.MODE_ALLOWED
    }

    fun captureActive(): Boolean =
        ScreenMirrorController.state.value.stage in
            setOf(ScreenMirrorStage.CONNECTING, ScreenMirrorStage.STREAMING)
}
