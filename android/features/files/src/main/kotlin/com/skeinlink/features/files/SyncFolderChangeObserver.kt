package com.skeinlink.features.files

import android.content.ContentResolver
import android.database.ContentObserver
import android.net.Uri
import android.util.Log
import kotlinx.coroutines.CancellationException

internal class SyncFolderChangeObserver(
    private val resolver: ContentResolver,
    treeUri: Uri,
    onChanged: () -> Unit,
) : AutoCloseable {
    private val observer =
        object : ContentObserver(null) {
            override fun onChange(selfChange: Boolean) = onChanged()
        }
    private val registered =
        try {
            val authority = requireNotNull(treeUri.authority)
            val uri =
                Uri
                    .Builder()
                    .scheme(ContentResolver.SCHEME_CONTENT)
                    .authority(authority)
                    .build()
            resolver.registerContentObserver(uri, true, observer)
            true
        } catch (error: CancellationException) {
            throw error
        } catch (
            @Suppress("TooGenericExceptionCaught") error: RuntimeException,
        ) {
            Log.w("SyncFolder", "Provider notifications unavailable; using periodic reconciliation", error)
            false
        }

    override fun close() {
        if (!registered) return
        try {
            resolver.unregisterContentObserver(observer)
        } catch (
            @Suppress("TooGenericExceptionCaught") error: RuntimeException,
        ) {
            Log.w("SyncFolder", "Could not unregister folder observer", error)
        }
    }
}
