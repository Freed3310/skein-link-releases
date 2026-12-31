package com.skeinlink.features.files

import android.content.ContentResolver
import android.content.Context
import android.net.Uri
import android.util.Log
import androidx.core.content.FileProvider
import java.io.File

private const val TAG = "FileTransfer"

internal fun viewerUri(
    context: Context,
    uri: Uri,
): Uri? =
    when (uri.scheme) {
        ContentResolver.SCHEME_CONTENT -> uri
        ContentResolver.SCHEME_FILE -> {
            val file = uri.path?.let(::File)
            if (file?.isFile != true) {
                Log.w(TAG, "File to open is no longer available")
                null
            } else {
                try {
                    FileProvider.getUriForFile(context, "${context.packageName}.transfer-files", file)
                } catch (error: IllegalArgumentException) {
                    Log.w(TAG, "File to open is outside shared storage", error)
                    null
                }
            }
        }
        else -> {
            Log.w(TAG, "Unsupported file URI scheme: ${uri.scheme}")
            null
        }
    }
