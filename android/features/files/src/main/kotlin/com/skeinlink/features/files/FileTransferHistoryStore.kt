package com.skeinlink.features.files

import android.content.Context
import android.content.SharedPreferences
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.io.File

private const val PREFS_NAME = "file_transfer_history"
private const val ITEMS_KEY = "items"

@Suppress("TooManyFunctions")
internal class FileTransferHistoryStore(
    context: Context,
) {
    private val previewDirectory = context.filesDir.resolve("file-transfer-previews")
    private val sourceDirectory = context.filesDir.resolve("file-transfer-sources")
    private val preferences = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    private val _items = MutableStateFlow(loadTransfers(preferences))
    val items: StateFlow<List<FileTransferItem>> = _items.asStateFlow()

    init {
        val retainedIds =
            _items.value
                .filter { it.sourcePath != null }
                .map { it.id }
                .toSet()
        sourceDirectory.listFiles()?.filter { it.isDirectory && it.name !in retainedIds }?.forEach(
            File::deleteRecursively,
        )
        persistTransfers(preferences, _items.value)
    }

    @Synchronized
    fun clearFinished() {
        val previous = _items.value
        val next = previous.filter { it.state.isUnfinished }
        persistTransfers(preferences, next)
        _items.value = next
        deleteDroppedFiles(previous, next, previewDirectory, sourceDirectory)
    }

    @Synchronized
    fun start(item: FileTransferItem) {
        update(item)
    }

    @Synchronized
    fun replace(item: FileTransferItem) {
        val index = _items.value.indexOfFirst { it.id == item.id }
        if (index < 0) {
            update(item)
            return
        }
        if (_items.value[index].state == FileTransferState.CANCELLED ||
            _items.value[index].state == FileTransferState.COMPLETED ||
            _items.value[index].state == FileTransferState.FAILED
        ) {
            return
        }
        val next = _items.value.toMutableList()
        next[index] = item
        _items.value = next
        persistTransfers(preferences, next)
    }

    @Synchronized
    fun markRunning(id: String) {
        updateState(id, FileTransferState.IN_PROGRESS)
    }

    @Synchronized
    fun pause(id: String) {
        updateState(id, FileTransferState.PAUSED)
    }

    @Synchronized
    fun waiting(id: String) {
        if (_items.value.firstOrNull { it.id == id }?.state != FileTransferState.PAUSED) {
            updateState(id, FileTransferState.WAITING)
        }
    }

    @Synchronized
    fun releaseSource(id: String) {
        val directory =
            _items.value
                .firstOrNull { it.id == id }
                ?.sourcePath
                ?.let(::File)
                ?.parentFile
                ?.takeIf { it.parentFile?.absolutePath == sourceDirectory.absolutePath } ?: return
        val next = _items.value.map { if (it.id == id) it.copy(sourcePath = null, localUri = null) else it }
        persistTransfers(preferences, next)
        _items.value = next
        directory.deleteRecursively()
    }

    @Synchronized
    fun cancel(id: String) {
        retry(id)
        updateState(id, FileTransferState.CANCELLED)
    }

    @Synchronized
    fun retry(id: String) {
        val current = _items.value.firstOrNull { it.id == id } ?: return
        if (current.state == FileTransferState.FAILED && current.sourcePath != null) {
            update(current.copy(state = FileTransferState.WAITING, error = null))
        }
    }

    @Synchronized
    fun progress(
        id: String,
        progress: Float,
    ) {
        val index = _items.value.indexOfFirst { it.id == id }
        if (index < 0) return
        if (!_items.value[index].state.isUnfinished) return
        val next = _items.value.toMutableList()
        val current = _items.value[index]
        val state =
            if (current.state == FileTransferState.PAUSED) {
                FileTransferState.PAUSED
            } else {
                FileTransferState.IN_PROGRESS
            }
        next[index] = current.copy(progress = progress.coerceIn(0f, 1f), state = state)
        _items.value = next
    }

    @Synchronized
    private fun updateState(
        id: String,
        state: FileTransferState,
    ) {
        val index = _items.value.indexOfFirst { it.id == id }
        if (index < 0) return
        val current = _items.value[index]
        if (current.state == FileTransferState.COMPLETED ||
            current.state == FileTransferState.FAILED ||
            current.state == FileTransferState.CANCELLED
        ) {
            return
        }
        val next = _items.value.toMutableList()
        next[index] =
            current.copy(
                state = state,
                error = if (state == FileTransferState.CANCELLED) "Transfer cancelled" else current.error,
            )
        _items.value = next
        persistTransfers(preferences, next)
    }

    @Synchronized
    fun complete(
        id: String,
        localUri: String? = null,
        folderUri: String? = null,
        previewPath: String? = null,
    ) {
        val current = _items.value.firstOrNull { it.id == id } ?: return
        if (current.state == FileTransferState.CANCELLED) return
        update(
            current.copy(
                progress = 1f,
                state = FileTransferState.COMPLETED,
                error = null,
                localUri = localUri ?: current.localUri,
                folderUri = folderUri ?: current.folderUri,
                previewPath = previewPath ?: current.previewPath,
            ),
        )
    }

    @Synchronized
    fun fail(
        id: String,
        error: String,
    ) {
        val current = _items.value.firstOrNull { it.id == id } ?: return
        if (current.state == FileTransferState.CANCELLED || current.state == FileTransferState.COMPLETED) return
        update(current.copy(state = FileTransferState.FAILED, error = error.take(160)))
    }

    @Synchronized
    private fun update(item: FileTransferItem) {
        val previous = _items.value
        val next = retainedTransferHistory(listOf(item) + _items.value.filterNot { it.id == item.id })
        _items.value = next
        persistTransfers(preferences, next)
        deleteDroppedFiles(previous, next, previewDirectory, sourceDirectory)
    }

    companion object {
        @Volatile private var instance: FileTransferHistoryStore? = null

        fun getInstance(context: Context): FileTransferHistoryStore =
            instance
                ?: synchronized(this) {
                    instance ?: FileTransferHistoryStore(context.applicationContext).also { instance = it }
                }
    }
}

private fun JSONObject.optionalString(key: String): String? = optString(key).takeIf { it.isNotBlank() && it != "null" }

private fun restoredTransferState(value: JSONObject): FileTransferState =
    restoreTransferState(
        FileTransferState.valueOf(value.getString("state")),
        value.optionalString("sourcePath") != null,
    )

private fun restoredTransferError(value: JSONObject): String? = value.optString("error").takeIf(String::isNotBlank)

private fun persistTransfers(
    preferences: SharedPreferences,
    items: List<FileTransferItem>,
) {
    val array = JSONArray()
    items.forEach { item ->
        array.put(
            JSONObject()
                .put("id", item.id)
                .put("fileName", item.fileName)
                .put("mimeType", item.mimeType)
                .put("sizeBytes", item.sizeBytes)
                .put("direction", item.direction.name)
                .put("peerName", item.peerName)
                .put("progress", item.progress.toDouble())
                .put("state", item.state.name)
                .put("timestamp", item.timestamp)
                .put("error", item.error)
                .put("localUri", item.localUri)
                .put("folderUri", item.folderUri)
                .put("previewPath", item.previewPath)
                .put("sourcePath", item.sourcePath)
                .put("peerId", item.peerId),
        )
    }
    check(preferences.edit().putString(ITEMS_KEY, array.toString()).commit()) { "Could not save file queue" }
}

@Suppress("SwallowedException")
private fun loadTransfers(preferences: SharedPreferences): List<FileTransferItem> =
    try {
        val encoded = preferences.getString(ITEMS_KEY, null) ?: return emptyList()
        val array = JSONArray(encoded)
        buildList {
            for (index in 0 until array.length()) {
                val value = array.getJSONObject(index)
                add(
                    FileTransferItem(
                        id = value.getString("id"),
                        fileName = value.getString("fileName"),
                        mimeType = value.optString("mimeType", "application/octet-stream"),
                        sizeBytes = value.optLong("sizeBytes", 0L),
                        direction = FileTransferDirection.valueOf(value.getString("direction")),
                        peerName = value.getString("peerName"),
                        progress = value.optDouble("progress", 0.0).toFloat(),
                        state = restoredTransferState(value),
                        timestamp = value.optLong("timestamp", 0L),
                        error = restoredTransferError(value),
                        localUri = value.optionalString("localUri"),
                        folderUri = value.optionalString("folderUri"),
                        previewPath = value.optionalString("previewPath"),
                        sourcePath = value.optionalString("sourcePath"),
                        peerId = value.optionalString("peerId"),
                    ),
                )
            }
        }
    } catch (e: JSONException) {
        emptyList()
    } catch (e: IllegalArgumentException) {
        emptyList()
    }

private fun deleteDroppedFiles(
    previous: List<FileTransferItem>,
    next: List<FileTransferItem>,
    previewDirectory: File,
    sourceDirectory: File,
) {
    val retainedPreviews = next.mapNotNullTo(mutableSetOf(), FileTransferItem::previewPath)
    previous
        .mapNotNull(FileTransferItem::previewPath)
        .filterNot(retainedPreviews::contains)
        .map(::File)
        .filter { it.parentFile?.absolutePath == previewDirectory.absolutePath }
        .forEach(File::delete)
    val retainedSources = next.mapNotNullTo(mutableSetOf(), FileTransferItem::sourcePath)
    previous
        .mapNotNull(FileTransferItem::sourcePath)
        .filterNot(retainedSources::contains)
        .map(::File)
        .mapNotNull(File::getParentFile)
        .filter { it.parentFile?.absolutePath == sourceDirectory.absolutePath }
        .forEach(File::deleteRecursively)
}
