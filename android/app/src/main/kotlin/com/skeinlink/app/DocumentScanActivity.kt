package com.skeinlink.app

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.util.Log
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.result.IntentSenderRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.lifecycleScope
import com.google.mlkit.vision.documentscanner.GmsDocumentScannerOptions
import com.google.mlkit.vision.documentscanner.GmsDocumentScanning
import com.google.mlkit.vision.documentscanner.GmsDocumentScanningResult
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkCenteredColumn
import com.skeinlink.design.SkeinLinkIcons
import com.skeinlink.design.SkeinLinkScreen
import com.skeinlink.design.SkeinLinkTheme
import com.skeinlink.design.SkeinLinkTopBar
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class DocumentScanActivity : ComponentActivity() {
    private val busy = mutableStateOf(false)
    private val ready = mutableStateOf(false)
    private val error = mutableStateOf(false)
    private var completed = false
    private var scannerOpen = false
    private var processing: Job? = null
    private val requestId: String by lazy { intent.getStringExtra(RemoteScanActivity.EXTRA_REQUEST_ID).orEmpty() }
    private val expiresAt: Long by lazy { intent.getLongExtra(RemoteScanActivity.EXTRA_EXPIRES_AT, 0) }
    private val scannerLauncher =
        registerForActivityResult(ActivityResultContracts.StartIntentSenderForResult()) { result ->
            scannerOpen = false
            busy.value = false
            if (!completed) {
                val pdf = GmsDocumentScanningResult.fromActivityResultIntent(result.data)?.pdf
                when {
                    result.resultCode != RESULT_OK -> complete("cancelled", goHome = true)
                    pdf == null || pdf.pageCount !in 1..MAX_DOCUMENT_PAGES -> error.value = true
                    else -> retainPdf(pdf.uri)
                }
            }
        }

    override fun attachBaseContext(newBase: Context) = super.attachBaseContext(newBase.withAppLanguage())

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val file = documentScanFile(this, requestId)
        if (file == null ||
            expiresAt <= System.currentTimeMillis() ||
            DocumentScanSession.requestId.value != requestId
        ) {
            finishAndRemoveTask()
            return
        }
        ready.value = savedInstanceState?.getBoolean("ready") == true && file.isFile
        scannerOpen = savedInstanceState?.getBoolean("scannerOpen") == true && !ready.value
        busy.value = scannerOpen
        ThemeStore.load(applicationContext)
        lifecycleScope.launch {
            DocumentScanSession.requestId.collect {
                if (it != requestId && !completed) complete("cancelled")
            }
        }
        lifecycleScope.launch {
            delay((expiresAt - System.currentTimeMillis()).coerceAtLeast(1))
            complete("expired")
        }
        setContent {
            val themeChoice by ThemeStore.choice.collectAsStateWithLifecycle()
            SkeinLinkTheme(themeChoice) {
                DocumentScanScreen(
                    busy.value,
                    ready.value,
                    error.value,
                    onConfirm = {
                        if (ready.value) {
                            complete(null, send = true, goHome = true)
                        } else {
                            startScanner()
                        }
                    },
                    onHome = { complete("cancelled", goHome = true) },
                )
            }
        }
        if (!scannerOpen && !ready.value) startScanner()
    }

    override fun onSaveInstanceState(outState: Bundle) {
        outState.putBoolean("scannerOpen", scannerOpen)
        outState.putBoolean("ready", ready.value)
        super.onSaveInstanceState(outState)
    }

    private fun startScanner() {
        if (completed || busy.value) return
        busy.value = true
        error.value = false
        val options =
            GmsDocumentScannerOptions
                .Builder()
                .setGalleryImportAllowed(false)
                .setPageLimit(MAX_DOCUMENT_PAGES)
                .setResultFormats(GmsDocumentScannerOptions.RESULT_FORMAT_PDF)
                .setScannerMode(GmsDocumentScannerOptions.SCANNER_MODE_FULL)
                .build()
        GmsDocumentScanning
            .getClient(options)
            .getStartScanIntent(this)
            .addOnSuccessListener { sender ->
                if (!completed && !isDestroyed) {
                    scannerOpen = true
                    scannerLauncher.launch(IntentSenderRequest.Builder(sender).build())
                }
            }.addOnFailureListener { failure ->
                Log.w("DocumentScan", "Could not open Google document scanner", failure)
                if (!completed && !isDestroyed) {
                    busy.value = false
                    error.value = true
                }
            }
    }

    private fun retainPdf(uri: Uri) {
        busy.value = true
        processing =
            lifecycleScope.launch {
                try {
                    withContext(Dispatchers.IO) { copyDocumentPdf(this@DocumentScanActivity, uri, requestId) }
                    if (!completed) ready.value = true
                } catch (
                    cancelled: kotlinx.coroutines.CancellationException,
                ) {
                    throw cancelled
                } catch (
                    @Suppress("TooGenericExceptionCaught") failure: Exception,
                ) {
                    Log.w("DocumentScan", "Could not prepare PDF", failure)
                    error.value = true
                } finally {
                    busy.value = false
                }
            }
    }

    private fun complete(
        reason: String?,
        send: Boolean = false,
        goHome: Boolean = false,
    ) {
        if (completed) return
        completed = true
        if (!send) {
            processing?.cancel()
            DocumentScanSession.cleanup(processing, documentScanFile(this, requestId))
        }
        ContextCompat.startForegroundService(
            this,
            Intent(this, ConnectionService::class.java)
                .setAction(ConnectionService.ACTION_REMOTE_SCAN_RESULT)
                .putExtra(ConnectionService.EXTRA_REMOTE_SCAN_REQUEST_ID, requestId)
                .putExtra(ConnectionService.EXTRA_REMOTE_SCAN_ERROR, reason)
                .putExtra(ConnectionService.EXTRA_DOCUMENT_SCAN_READY, send),
        )
        if (goHome) {
            startActivity(
                Intent(this, MainActivity::class.java)
                    .setAction(MainActivity.ACTION_OPEN_HOME)
                    .addFlags(
                        Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or
                            Intent.FLAG_ACTIVITY_SINGLE_TOP,
                    ),
            )
        }
        finishAndRemoveTask()
    }
}

@Composable
internal fun DocumentScanScreen(
    isBusy: Boolean,
    isReady: Boolean,
    hasError: Boolean,
    onConfirm: () -> Unit,
    onHome: () -> Unit,
) {
    BackHandler(onBack = onHome)
    if (!isReady && !hasError) {
        SkeinLinkScreen {
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                CircularProgressIndicator()
            }
        }
        return
    }
    SkeinLinkScreen {
        Column(Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing)) {
            SkeinLinkTopBar(
                title = stringResource(R.string.document_scan_title),
                backDescription = stringResource(R.string.nav_back),
                onBack = onHome,
                modifier = Modifier.padding(horizontal = 20.dp, vertical = 12.dp),
            )
            SkeinLinkCenteredColumn(
                modifier = Modifier.weight(1f),
                safeDrawing = false,
                verticalArrangement = Arrangement.spacedBy(20.dp, Alignment.CenterVertically),
            ) {
                Icon(SkeinLinkIcons.Document, null, Modifier.size(64.dp))
                Text(
                    documentScanMessage(isReady),
                    Modifier.fillMaxWidth(),
                    textAlign = TextAlign.Center,
                )
                androidx.compose.animation.AnimatedVisibility(
                    visible = isBusy,
                    enter =
                        androidx.compose.animation.fadeIn(
                            androidx.compose.animation.core
                                .tween(240),
                        ),
                    exit =
                        androidx.compose.animation.fadeOut(
                            androidx.compose.animation.core
                                .tween(180),
                        ),
                ) { CircularProgressIndicator(Modifier.size(28.dp)) }
                SkeinLinkButton(onClick = onConfirm, enabled = !isBusy, modifier = Modifier.fillMaxWidth()) {
                    Text(
                        documentScanActionLabel(isReady),
                        textAlign = TextAlign.Center,
                    )
                }
            }
        }
    }
}

@Composable
private fun documentScanMessage(isReady: Boolean): String =
    if (isReady) {
        stringResource(R.string.document_scan_ready, activePeerLabel())
    } else {
        stringResource(R.string.document_scan_failed)
    }

@Composable
private fun documentScanActionLabel(isReady: Boolean): String =
    if (isReady) {
        stringResource(R.string.document_scan_send, activePeerLabel())
    } else {
        stringResource(R.string.document_scan_start)
    }
