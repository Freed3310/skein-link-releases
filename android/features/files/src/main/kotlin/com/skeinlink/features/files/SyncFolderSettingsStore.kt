package com.skeinlink.features.files

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

private const val SYNC_FOLDER_PREFS = "sync_folder_settings"
private const val SYNC_FOLDER_TREE_URI = "tree_uri"
private const val SYNC_FOLDER_DISPLAY_PATH = "display_path"

data class SyncFolderSettings(
    val treeUri: String? = null,
    val displayPath: String? = null,
) {
    val enabled: Boolean get() = treeUri != null
}

class SyncFolderSettingsStore private constructor(
    private val context: Context,
) {
    private val preferences = context.getSharedPreferences(SYNC_FOLDER_PREFS, Context.MODE_PRIVATE)
    private var namespace: String? = null
    private val mutableSettings = MutableStateFlow(load())
    val settings: StateFlow<SyncFolderSettings> = mutableSettings.asStateFlow()

    internal fun selectPair(namespace: String?) {
        this.namespace = namespace
        mutableSettings.value = load()
    }

    fun selectDirectory(uri: Uri) {
        val old = mutableSettings.value.treeUri
        context.contentResolver.takePersistableUriPermission(
            uri,
            Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION,
        )
        val path = displayPath(uri)
        preferences
            .edit()
            .putString(key(SYNC_FOLDER_TREE_URI), uri.toString())
            .putString(key(SYNC_FOLDER_DISPLAY_PATH), path)
            .apply()
        if (old != null && old != uri.toString()) releaseIfUnused(old)
        mutableSettings.value = SyncFolderSettings(uri.toString(), path)
    }

    fun disable() {
        val old = mutableSettings.value.treeUri
        preferences
            .edit()
            .remove(key(SYNC_FOLDER_TREE_URI))
            .remove(key(SYNC_FOLDER_DISPLAY_PATH))
            .apply()
        old?.let(::releaseIfUnused)
        mutableSettings.value = SyncFolderSettings()
    }

    private fun load() =
        SyncFolderSettings(
            treeUri = preferences.getString(key(SYNC_FOLDER_TREE_URI), null),
            displayPath = preferences.getString(key(SYNC_FOLDER_DISPLAY_PATH), null),
        )

    private fun displayPath(uri: Uri): String {
        val id = runCatching { DocumentsContract.getTreeDocumentId(uri) }.getOrNull()
        return id?.substringAfter(':')?.ifBlank { null }
            ?: uri.lastPathSegment.orEmpty().ifBlank { uri.toString() }
    }

    private fun key(base: String) = namespace?.let { "$base/$it" } ?: base

    private fun releaseIfUnused(uri: String) {
        if (preferences.all.any { (key, value) -> key.startsWith(SYNC_FOLDER_TREE_URI) && value == uri }) return
        runCatching {
            context.contentResolver.releasePersistableUriPermission(
                Uri.parse(uri),
                Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION,
            )
        }
    }

    companion object {
        @Volatile private var instance: SyncFolderSettingsStore? = null

        fun getInstance(context: Context): SyncFolderSettingsStore =
            instance ?: synchronized(this) {
                instance ?: SyncFolderSettingsStore(context.applicationContext).also { instance = it }
            }
    }
}
