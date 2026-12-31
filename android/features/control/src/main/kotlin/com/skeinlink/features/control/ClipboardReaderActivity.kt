package com.skeinlink.features.control

import android.app.Activity
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.util.Log
import com.skeinlink.features.clipboard.ClipboardCoordinator

private const val TAG = "ClipboardReader"
private const val READ_TIMEOUT_MS = 500L

class ClipboardReaderActivity : Activity() {
    private var handled = false
    private val timeoutHandler = Handler(Looper.getMainLooper())

    private val timeoutRunnable = Runnable { markHandledAndFinish() }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        overridePendingTransition(0, 0)
        timeoutHandler.postDelayed(timeoutRunnable, READ_TIMEOUT_MS)
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) readAndFinish()
    }

    override fun onDestroy() {
        timeoutHandler.removeCallbacks(timeoutRunnable)
        super.onDestroy()
    }

    private fun readAndFinish() {
        if (handled) return
        handled = true
        timeoutHandler.removeCallbacks(timeoutRunnable)
        val clip = readClipboard()
        Log.i(TAG, "read clipboard item=${clip?.description?.getMimeType(0)}")
        ClipboardCoordinator.getInstance(applicationContext).ingestExternallyReadClip(clip)
        finishOnce()
    }

    private fun markHandledAndFinish() {
        handled = true
        finishOnce()
    }

    private fun readClipboard(): ClipData? =
        (getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager)
            .primaryClip
            ?.takeIf { it.itemCount > 0 }

    private fun finishOnce() {
        if (isFinishing) return
        finish()
        overridePendingTransition(0, 0)
    }
}
