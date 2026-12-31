package com.skeinlink.features.clipboard

import android.annotation.SuppressLint
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.net.Uri
import android.os.Looper
import android.os.PersistableBundle
import android.os.SystemClock
import android.util.Log
import androidx.core.content.FileProvider
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException

private const val TAG = "ClipboardCoordinator"
private const val LOCAL_CLIP_LABEL = "Skein Link"
private const val REMOTE_CLIP_LABEL = "com.skeinlink.remote"
private const val REMOTE_IMAGE_DIRECTORY = "shared_clipboard"
private const val EXTRA_IS_REMOTE_DEVICE = "android.content.extra.IS_REMOTE_DEVICE"
private val IMAGE_EXTENSIONS = setOf("png", "jpg", "jpeg", "gif", "bmp", "webp")

class LocalClipboardChange internal constructor(
    val content: ClipboardContent,
    internal val changeId: Long,
) {
    internal constructor(text: String, changeId: Long) : this(ClipboardContent.Text(text), changeId)

    val text: String
        get() = (content as? ClipboardContent.Text)?.value.orEmpty()
}

@Suppress("TooManyFunctions")
class ClipboardCoordinator private constructor(
    private val context: Context,
) {
    private val clipboardManager = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

    private var osListener: ClipboardManager.OnPrimaryClipChangedListener? = null
    private val subscribers = LinkedHashMap<Any, (LocalClipboardChange) -> Unit>()
    private var nextChangeId = 0L

    @Volatile private var lastRemoteWriteAt = Long.MIN_VALUE

    suspend fun applyRemoteText(text: String) {
        if (text.isBlank()) return
        withContext(Dispatchers.Main.immediate) {
            markRemoteWrite()
            clipboardManager.setPrimaryClip(
                ClipData.newPlainText(REMOTE_CLIP_LABEL, text).markAsRemote(),
            )
        }
    }

    suspend fun applyRemoteImage(
        data: ByteArray,
        mimeType: String,
    ) {
        val content = ClipboardContent.Image(data, mimeType)
        if (content.isEmpty()) return
        setImageClipboard(content, REMOTE_CLIP_LABEL, markAsRemote = true)
    }

    suspend fun copyImageToClipboard(
        data: ByteArray,
        mimeType: String,
    ) {
        assertMainThread()
        val content = ClipboardContent.Image(data, mimeType)
        if (content.isEmpty()) return
        setImageClipboard(content, LOCAL_CLIP_LABEL, markAsRemote = false)
    }

    private suspend fun setImageClipboard(
        content: ClipboardContent.Image,
        label: String,
        markAsRemote: Boolean,
    ) {
        val file = withContext(Dispatchers.IO) { writeClipboardImage(content) } ?: return
        withContext(Dispatchers.Main.immediate) {
            if (markAsRemote) markRemoteWrite()
            val uri =
                FileProvider.getUriForFile(
                    context,
                    "${context.packageName}.clipboard-files",
                    file,
                )
            val clip = ClipData.newUri(context.contentResolver, label, uri)
            clipboardManager.setPrimaryClip(
                if (markAsRemote) clip.markAsRemote() else clip,
            )
        }
    }

    fun copyToClipboard(text: String) {
        assertMainThread()
        if (text.isBlank()) return
        clipboardManager.setPrimaryClip(ClipData.newPlainText(LOCAL_CLIP_LABEL, text))
    }

    fun ingestExternallyReadText(
        text: String,
        clipLabel: String? = null,
    ) {
        assertMainThread()
        if (text.isBlank() || isRemoteOriginLabel(clipLabel)) return
        val change = LocalClipboardChange(text, ++nextChangeId)
        subscribers.values.toList().forEach { it(change) }
    }

    fun ingestExternallyReadClip(clip: ClipData?) {
        assertMainThread()
        processClip(clip)
    }

    fun observeLocalChanges(onChange: (LocalClipboardChange) -> Unit): () -> Unit {
        assertMainThread()

        val key = Any()
        subscribers[key] = onChange
        ensureOsListenerRegistered()

        return {
            assertMainThread()
            subscribers.remove(key)
            if (subscribers.isEmpty()) {
                osListener?.let(clipboardManager::removePrimaryClipChangedListener)
                osListener = null
            }
        }
    }

    private fun ensureOsListenerRegistered() {
        if (osListener != null) return
        val listener =
            ClipboardManager.OnPrimaryClipChangedListener {
                assertMainThread()
                processClip(clipboardManager.primaryClip)
            }
        osListener = listener
        clipboardManager.addPrimaryClipChangedListener(listener)
    }

    private fun processClip(clip: ClipData?) {
        val current = clip?.takeIf { it.itemCount > 0 }
        if (current != null && !isRemoteOriginLabel(current.description.label?.toString())) {
            val changeId = ++nextChangeId
            val imageUris = current.imageUris()
            if (imageUris.isNotEmpty()) {
                readImage(imageUris, changeId)
            } else {
                current
                    .getItemAt(0)
                    .coerceToText(context)
                    ?.toString()
                    ?.takeIf { it.isNotBlank() }
                    ?.let { text -> dispatch(LocalClipboardChange(ClipboardContent.Text(text), changeId)) }
            }
        }
    }

    private fun readImage(
        uris: List<Uri>,
        changeId: Long,
    ) {
        scope.launch {
            val image =
                withContext(Dispatchers.IO) {
                    uris.firstNotNullOfOrNull { uri -> ClipboardImageNormalizer.fromUri(context, uri) }
                } ?: return@launch
            dispatch(LocalClipboardChange(image, changeId))
        }
    }

    private fun ClipData.imageUris(): List<Uri> {
        val clipboardDeclaresImage = description.hasMimeType("image/*")
        return buildList {
            repeat(itemCount) { index ->
                val item = getItemAt(index)
                item.uri?.let(::add)
                item.intent?.data?.let(::add)
                item
                    .coerceToText(context)
                    ?.toString()
                    ?.trim()
                    ?.toImageUriOrNull()
                    ?.let(::add)
            }
        }.distinct().filter { uri -> clipboardDeclaresImage || uri.isLikelyImage() }
    }

    private fun Uri.isLikelyImage(): Boolean {
        val mimeType = runCatching { context.contentResolver.getType(this) }.getOrNull()
        if (mimeType?.isImageMimeType() == true) return true
        return lastPathSegment
            ?.substringAfterLast('.', missingDelimiterValue = "")
            ?.lowercase() in IMAGE_EXTENSIONS
    }

    private fun dispatch(change: LocalClipboardChange) {
        subscribers.values.toList().forEach { it(change) }
    }

    private fun writeClipboardImage(content: ClipboardContent.Image): File? =
        try {
            val directory = File(context.filesDir, REMOTE_IMAGE_DIRECTORY).apply { mkdirs() }
            directory.listFiles()?.forEach { old -> old.delete() }
            val file = File(directory, "current.${content.mimeType.fileExtension()}")
            file.outputStream().use { it.write(content.data) }
            file
        } catch (e: IOException) {
            Log.w(TAG, "Could not persist remote clipboard image", e)
            null
        }

    private fun isRemoteOriginLabel(label: String?): Boolean = label == REMOTE_CLIP_LABEL

    private fun ClipData.markAsRemote(): ClipData =
        apply {
            description.extras =
                (description.extras ?: PersistableBundle()).apply {
                    putBoolean(EXTRA_IS_REMOTE_DEVICE, true)
                }
        }

    fun isRecentRemoteWrite(): Boolean =
        SystemClock.elapsedRealtime() - lastRemoteWriteAt in 0..REMOTE_CONFIRMATION_WINDOW_MS

    private fun markRemoteWrite() {
        lastRemoteWriteAt = SystemClock.elapsedRealtime()
    }

    private fun assertMainThread() {
        check(Looper.myLooper() == Looper.getMainLooper()) {
            "ClipboardCoordinator must only be touched from the main thread"
        }
    }

    companion object {
        private const val REMOTE_CONFIRMATION_WINDOW_MS = 1_500L

        @SuppressLint("StaticFieldLeak")
        @Volatile
        private var instance: ClipboardCoordinator? = null

        fun getInstance(context: Context): ClipboardCoordinator =
            instance ?: synchronized(this) {
                instance ?: ClipboardCoordinator(context.applicationContext).also { instance = it }
            }

        internal fun resetForTesting() {
            instance?.scope?.cancel()
            instance = null
        }
    }
}

private fun String.fileExtension(): String =
    when (lowercase()) {
        "image/jpeg", "image/jpg" -> "jpg"
        "image/gif" -> "gif"
        "image/webp" -> "webp"
        else -> "png"
    }

private fun String.toImageUriOrNull(): Uri? =
    when {
        startsWith("content://") || startsWith("file://") || startsWith("android.resource://") -> Uri.parse(this)
        startsWith("/") -> Uri.fromFile(File(this))
        else -> null
    }
