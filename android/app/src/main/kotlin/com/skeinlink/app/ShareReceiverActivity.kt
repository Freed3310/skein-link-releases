package com.skeinlink.app

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.util.Log
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.core.content.IntentCompat
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.ConnectionStateHolder

private const val TAG = "ShareReceiver"

class ShareReceiverActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val uris = sharedUris(intent)
        val fileUris = uris.filter { it.scheme == "content" || it.scheme == "file" }
        val textLink =
            sharedWebLink(
                intent
                    .getCharSequenceExtra(Intent.EXTRA_TEXT)
                    ?.toString()
                    .orEmpty(),
            )
                ?: intent.clipData?.let { clipData ->
                    (0 until clipData.itemCount).firstNotNullOfOrNull { index ->
                        clipData
                            .getItemAt(index)
                            .text
                            ?.toString()
                            ?.let(::sharedWebLink)
                    }
                }
        val hasExplicitStream = IntentCompat.getParcelableExtra(intent, Intent.EXTRA_STREAM, Uri::class.java) != null
        Log.i(
            TAG,
            "Shared action=${intent.action} mime=${intent.type} linkPresent=${textLink != null} " +
                "explicitStream=$hasExplicitStream fileUriCount=${fileUris.size}",
        )
        val url =
            if (intent.action == Intent.ACTION_SEND && prefersSharedWebLink(intent.type, hasExplicitStream)) {
                textLink ?: uris.firstNotNullOfOrNull { validWebLink(it.toString()) }
            } else {
                null
            }
        if (url != null) {
            if (ConnectionStateHolder.current.value == ConnectionState.CONNECTED) {
                runCatching { ConnectionService.shareLink(applicationContext, url) }
                    .onFailure { Log.e(TAG, "Could not send shared link", it) }
            } else {
                Toast
                    .makeText(
                        this,
                        getString(
                            R.string.link_handoff_disconnected,
                            com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel,
                        ),
                        Toast.LENGTH_SHORT,
                    ).show()
            }
        } else if (fileUris.isNotEmpty()) {
            runCatching { ConnectionService.shareFiles(applicationContext, fileUris) }
                .onFailure { Log.e(TAG, "Could not hand shared files to the connection service", it) }
        }
        finishAndRemoveTask()
    }

    private fun sharedUris(intent: Intent): List<Uri> =
        buildList {
            intent.clipData?.let { clipData ->
                repeat(clipData.itemCount) { index -> clipData.getItemAt(index).uri?.let(::add) }
            }
            when (intent.action) {
                Intent.ACTION_SEND ->
                    IntentCompat
                        .getParcelableExtra(intent, Intent.EXTRA_STREAM, Uri::class.java)
                        ?.let(::add)
                Intent.ACTION_SEND_MULTIPLE ->
                    IntentCompat
                        .getParcelableArrayListExtra(intent, Intent.EXTRA_STREAM, Uri::class.java)
                        ?.let(::addAll)
            }
        }.distinct()
}
