package com.skeinlink.app

import android.content.Context
import android.net.Uri
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.skeinlink.features.files.FileTransferDirection
import com.skeinlink.features.files.FileTransferItem
import com.skeinlink.features.files.FileTransferState
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File

internal suspend fun homeFileIsAvailable(
    context: Context,
    uriString: String?,
): Boolean =
    withContext(Dispatchers.IO) {
        runCatching {
            val uri = uriString?.let(Uri::parse)
            when (uri?.scheme) {
                "file" -> uri.path?.let(::File)?.let { it.isFile && it.canRead() } == true
                "content" -> context.contentResolver.openAssetFileDescriptor(uri, "r")?.use { true } == true
                else -> false
            }
        }.getOrDefault(false)
    }

@Composable
internal fun rememberHomeFileAvailability(transfer: FileTransferItem): State<Boolean?> {
    val context = LocalContext.current.applicationContext
    val owner = LocalLifecycleOwner.current
    var revision by remember { mutableIntStateOf(0) }
    DisposableEffect(owner) {
        val observer =
            LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_RESUME) revision++
            }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }
    return produceState<Boolean?>(null, transfer.id, transfer.localUri, transfer.state, revision) {
        value = null
        value =
            if (transfer.direction == FileTransferDirection.RECEIVED && transfer.state != FileTransferState.COMPLETED) {
                false
            } else {
                homeFileIsAvailable(context, transfer.localUri)
            }
    }
}
