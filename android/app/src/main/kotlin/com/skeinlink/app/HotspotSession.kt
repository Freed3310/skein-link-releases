package com.skeinlink.app

import android.util.Log
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch

private const val TAG = "HotspotSession"

internal class HotspotSession(
    private val manager: HotspotManager,
    private val scope: CoroutineScope,
) {
    fun openSettings(
        requestId: String,
        send: suspend (ByteArray) -> Unit,
    ): Boolean {
        HotspotStateHolder.onSettingsOpening()
        val error = manager.openSettings()
        reportSettingsResult(requestId, error, send)
        return error == null
    }

    fun reportSettingsResult(
        requestId: String,
        error: String?,
        send: suspend (ByteArray) -> Unit,
    ) {
        Log.i(TAG, "System hotspot settings result: opened=${error == null}")
        HotspotStateHolder.onSettingsResult(error)
        scope.launch { send(frameFor(requestId, error)) }
    }

    private fun frameFor(
        requestId: String,
        error: String?,
    ): ByteArray =
        MessageCodec.encode(
            Message.HotspotCredentials(
                requestId = requestId,
                ssid = "",
                passphrase = "",
                error = error,
            ),
        )
}
