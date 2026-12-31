package com.skeinlink.features.mirror

import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.net.Uri
import android.os.Environment
import android.provider.DocumentsContract
import android.provider.MediaStore
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext
import java.io.IOException
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter

data class MirrorScreenshotSettings(
    val treeUri: String? = null,
    val displayPath: String? = null,
)

class MirrorScreenshotStorage private constructor(
    private val context: Context,
) {
    private val preferences = context.getSharedPreferences(PREFERENCES_NAME, Context.MODE_PRIVATE)
    private val mutableSettings = MutableStateFlow(load())
    val settings: StateFlow<MirrorScreenshotSettings> = mutableSettings.asStateFlow()

    fun selectDirectory(uri: Uri) {
        mutableSettings.value.treeUri
            ?.let(Uri::parse)
            ?.takeIf { it != uri }
            ?.let(::releasePermission)
        context.contentResolver.takePersistableUriPermission(
            uri,
            Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION,
        )
        val displayPath =
            runCatching { DocumentsContract.getTreeDocumentId(uri).substringAfter(':') }
                .getOrNull()
                .orEmpty()
                .ifBlank { uri.lastPathSegment.orEmpty().ifBlank { uri.toString() } }
        preferences
            .edit()
            .putString(TREE_URI_KEY, uri.toString())
            .putString(DISPLAY_PATH_KEY, displayPath)
            .apply()
        mutableSettings.value = MirrorScreenshotSettings(uri.toString(), displayPath)
    }

    fun useDefaultDirectory() {
        mutableSettings.value.treeUri
            ?.let(Uri::parse)
            ?.let(::releasePermission)
        preferences
            .edit()
            .remove(TREE_URI_KEY)
            .remove(DISPLAY_PATH_KEY)
            .apply()
        mutableSettings.value = MirrorScreenshotSettings()
    }

    suspend fun save(bitmap: Bitmap): Uri =
        withContext(Dispatchers.IO) {
            val name = "SkeinLink-${FILE_NAME_FORMAT.format(LocalDateTime.now())}.png"
            val selectedTree = mutableSettings.value.treeUri?.let(Uri::parse)
            if (selectedTree != null) {
                saveToTree(selectedTree, name, bitmap)
            } else {
                saveToPictures(name, bitmap)
            }
        }

    private fun saveToTree(
        tree: Uri,
        name: String,
        bitmap: Bitmap,
    ): Uri {
        val parent =
            DocumentsContract.buildDocumentUriUsingTree(tree, DocumentsContract.getTreeDocumentId(tree))
        val target =
            DocumentsContract.createDocument(context.contentResolver, parent, "image/png", name)
                ?: throw IOException("Could not create screenshot file")
        write(target, bitmap)
        return target
    }

    private fun saveToPictures(
        name: String,
        bitmap: Bitmap,
    ): Uri {
        val values =
            ContentValues().apply {
                put(MediaStore.Images.Media.DISPLAY_NAME, name)
                put(MediaStore.Images.Media.MIME_TYPE, "image/png")
                put(MediaStore.Images.Media.RELATIVE_PATH, "$DEFAULT_RELATIVE_PATH/")
                put(MediaStore.Images.Media.IS_PENDING, 1)
            }
        val uri =
            context.contentResolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values)
                ?: throw IOException("Could not create screenshot in Pictures")
        return runCatching {
            write(uri, bitmap)
            values.clear()
            values.put(MediaStore.Images.Media.IS_PENDING, 0)
            context.contentResolver.update(uri, values, null, null)
            uri
        }.getOrElse { error ->
            context.contentResolver.delete(uri, null, null)
            throw error
        }
    }

    private fun write(
        uri: Uri,
        bitmap: Bitmap,
    ) {
        context.contentResolver.openOutputStream(uri, "w")?.use { output ->
            check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, output))
        } ?: throw IOException("Could not open screenshot destination")
    }

    private fun load(): MirrorScreenshotSettings =
        MirrorScreenshotSettings(
            treeUri = preferences.getString(TREE_URI_KEY, null),
            displayPath = preferences.getString(DISPLAY_PATH_KEY, null),
        )

    private fun releasePermission(uri: Uri) {
        runCatching {
            context.contentResolver.releasePersistableUriPermission(
                uri,
                Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION,
            )
        }
    }

    companion object {
        val DEFAULT_RELATIVE_PATH = "${Environment.DIRECTORY_PICTURES}/Skein Link/Screenshots"
        private const val PREFERENCES_NAME = "mirror_screenshot_settings"
        private const val TREE_URI_KEY = "tree_uri"
        private const val DISPLAY_PATH_KEY = "display_path"
        private val FILE_NAME_FORMAT = DateTimeFormatter.ofPattern("yyyy-MM-dd-HHmmss")

        @Volatile private var instance: MirrorScreenshotStorage? = null

        fun getInstance(context: Context): MirrorScreenshotStorage =
            instance
                ?: synchronized(this) {
                    instance ?: MirrorScreenshotStorage(context.applicationContext).also { instance = it }
                }
    }
}
