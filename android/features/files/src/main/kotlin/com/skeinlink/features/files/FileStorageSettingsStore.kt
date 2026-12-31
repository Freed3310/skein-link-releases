package com.skeinlink.features.files

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

private const val STORAGE_PREFS_NAME = "file_storage_settings"
private const val TREE_URI_KEY = "tree_uri"
private const val DISPLAY_PATH_KEY = "display_path"
private const val CREATE_SUBFOLDER_KEY = "create_skein_link_folder"

data class FileStorageSettings(
    val treeUri: String?,
    val displayPath: String?,
    val createSkeinLinkFolder: Boolean,
)

class FileStorageSettingsStore private constructor(
    private val context: Context,
) {
    private val preferences = context.getSharedPreferences(STORAGE_PREFS_NAME, Context.MODE_PRIVATE)
    private val _settings = MutableStateFlow(load())
    val settings: StateFlow<FileStorageSettings> = _settings.asStateFlow()

    fun selectDirectory(uri: Uri) {
        val previousUri = _settings.value.treeUri
        if (previousUri != null && previousUri != uri.toString()) {
            releasePermission(Uri.parse(previousUri))
        }
        context.contentResolver.takePersistableUriPermission(
            uri,
            Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION,
        )
        val displayPath = displayPath(uri)
        preferences
            .edit()
            .putString(TREE_URI_KEY, uri.toString())
            .putString(DISPLAY_PATH_KEY, displayPath)
            .apply()
        _settings.value = _settings.value.copy(treeUri = uri.toString(), displayPath = displayPath)
    }

    fun useDefaultDirectory() {
        _settings.value.treeUri
            ?.let(Uri::parse)
            ?.let(::releasePermission)
        preferences
            .edit()
            .remove(TREE_URI_KEY)
            .remove(DISPLAY_PATH_KEY)
            .apply()
        _settings.value = _settings.value.copy(treeUri = null, displayPath = null)
    }

    fun setCreateSkeinLinkFolder(enabled: Boolean) {
        preferences.edit().putBoolean(CREATE_SUBFOLDER_KEY, enabled).apply()
        _settings.value = _settings.value.copy(createSkeinLinkFolder = enabled)
    }

    private fun load(): FileStorageSettings =
        FileStorageSettings(
            treeUri = preferences.getString(TREE_URI_KEY, null),
            displayPath = preferences.getString(DISPLAY_PATH_KEY, null),
            createSkeinLinkFolder = preferences.getBoolean(CREATE_SUBFOLDER_KEY, true),
        )

    private fun displayPath(uri: Uri): String {
        val documentId = runCatching { DocumentsContract.getTreeDocumentId(uri) }.getOrNull()
        val documentPath = documentId?.substringAfter(':', missingDelimiterValue = "").orEmpty()
        return documentPath.ifBlank { uri.lastPathSegment.orEmpty().ifBlank { uri.toString() } }
    }

    private fun releasePermission(uri: Uri) {
        runCatching {
            context.contentResolver.releasePersistableUriPermission(
                uri,
                Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION,
            )
        }
    }

    companion object {
        @Volatile private var instance: FileStorageSettingsStore? = null

        fun getInstance(context: Context): FileStorageSettingsStore =
            instance
                ?: synchronized(this) {
                    instance ?: FileStorageSettingsStore(context.applicationContext).also { instance = it }
                }
    }
}

fun effectiveStoragePath(
    settings: FileStorageSettings,
    defaultDirectoryName: String,
    subfolderName: String,
): String {
    val base = settings.displayPath?.trimEnd('/')?.ifBlank { defaultDirectoryName } ?: defaultDirectoryName
    return if (settings.createSkeinLinkFolder) "$base/$subfolderName" else base
}
