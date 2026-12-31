package com.skeinlink.app

import android.content.Context
import android.content.Intent
import android.nfc.NfcAdapter
import android.nfc.Tag
import android.nfc.tech.IsoDep
import android.nfc.tech.Ndef
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.design.SkeinLinkTheme
import java.util.concurrent.atomic.AtomicBoolean

class RemoteScanActivity :
    ComponentActivity(),
    NfcAdapter.ReaderCallback {
    private val completed = AtomicBoolean(false)
    private val nfcAdapter by lazy { NfcAdapter.getDefaultAdapter(this) }
    private var nfcMode = false
    private var nfcReaderReady = false
    private val requestId: String by lazy { intent.getStringExtra(EXTRA_REQUEST_ID).orEmpty() }
    private val expiresAt: Long by lazy { intent.getLongExtra(EXTRA_EXPIRES_AT, 0) }

    override fun attachBaseContext(newBase: Context) {
        super.attachBaseContext(newBase.withAppLanguage())
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (requestId.isBlank() || expiresAt <= System.currentTimeMillis()) {
            finish()
            return
        }
        ThemeStore.load(applicationContext)
        setContent {
            val themeChoice by ThemeStore.choice.collectAsStateWithLifecycle()
            SkeinLinkTheme(themeChoice) {
                RemoteScannerScreen(
                    nfcAvailable = nfcAdapter?.isEnabled == true,
                    onNfcModeChanged = { enabled, cameraWasActive ->
                        nfcMode = enabled
                        nfcReaderReady = enabled && !cameraWasActive
                        if (!enabled) {
                            nfcAdapter?.disableReaderMode(this)
                        } else if (nfcReaderReady) {
                            enableNfcReader()
                        }
                    },
                    onCameraClosed = {
                        if (nfcMode) {
                            nfcReaderReady = true
                            if (lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) enableNfcReader()
                        }
                    },
                    onBack = { complete(error = "cancelled") },
                    onBarcode = { value, format ->
                        complete(RemoteScanPayload(kind = classifyBarcode(value), format = format, value = value))
                    },
                )
            }
        }
    }

    override fun onResume() {
        super.onResume()
        if (nfcMode && nfcReaderReady) enableNfcReader()
    }

    private fun enableNfcReader() {
        nfcAdapter?.enableReaderMode(
            this,
            this,
            NfcAdapter.FLAG_READER_NFC_A or
                NfcAdapter.FLAG_READER_NFC_B or
                NfcAdapter.FLAG_READER_NFC_F or
                NfcAdapter.FLAG_READER_NFC_V,
            null,
        )
    }

    override fun onPause() {
        nfcAdapter?.disableReaderMode(this)
        super.onPause()
    }

    override fun onTagDiscovered(tag: Tag) {
        val records =
            runCatching {
                Ndef.get(tag)?.cachedNdefMessage?.records.orEmpty().map { record ->
                    RawNdefRecord(record.tnf, record.type ?: byteArrayOf(), record.payload ?: byteArrayOf())
                }
            }.getOrDefault(emptyList())
        val isoDep = if (records.isEmpty()) IsoDep.get(tag) else null
        val cardResult =
            isoDep?.let { card ->
                runCatching {
                    card.use {
                        it.connect()
                        it.timeout = 1_500
                        EmvPanReader.read(it::transceive)
                    }
                }.getOrNull()
            }
        runOnUiThread {
            when {
                cardResult is EmvPanReader.Result.Number ->
                    complete(RemoteScanPayload("card_pan", "EMV_PAN", cardResult.pan))
                cardResult == EmvPanReader.Result.NumberUnavailable ||
                    cardResult == EmvPanReader.Result.NotPaymentCard -> complete(error = "card_number_unavailable")
                isoDep != null && cardResult == null -> complete(error = "nfc_read_failed")
                else -> complete(NfcPayloadDecoder.decode(records, tag.id ?: byteArrayOf()))
            }
        }
    }

    private fun complete(
        payload: RemoteScanPayload? = null,
        error: String? = null,
    ) {
        if (!completed.compareAndSet(false, true)) return
        ContextCompat.startForegroundService(
            this,
            Intent(this, ConnectionService::class.java)
                .setAction(ConnectionService.ACTION_REMOTE_SCAN_RESULT)
                .putExtra(ConnectionService.EXTRA_REMOTE_SCAN_REQUEST_ID, requestId)
                .putExtra(ConnectionService.EXTRA_REMOTE_SCAN_KIND, payload?.kind.orEmpty())
                .putExtra(ConnectionService.EXTRA_REMOTE_SCAN_FORMAT, payload?.format.orEmpty())
                .putExtra(ConnectionService.EXTRA_REMOTE_SCAN_VALUE, payload?.value.orEmpty())
                .putExtra(ConnectionService.EXTRA_REMOTE_SCAN_ERROR, error),
        )
        finish()
    }

    companion object {
        internal const val EXTRA_REQUEST_ID = "com.skeinlink.app.extra.REMOTE_SCAN_REQUEST_ID"
        internal const val EXTRA_EXPIRES_AT = "com.skeinlink.app.extra.REMOTE_SCAN_EXPIRES_AT"

        private fun classifyBarcode(value: String): String =
            when {
                value.startsWith("WIFI:", ignoreCase = true) -> "wifi"
                value.startsWith("http://", ignoreCase = true) || value.startsWith("https://", ignoreCase = true) ->
                    "url"
                else -> "barcode"
            }
    }
}
