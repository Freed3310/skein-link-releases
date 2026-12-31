package com.skeinlink.features.clipboard

import android.annotation.SuppressLint
import android.content.Context
import android.util.Log
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.longPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import com.skeinlink.features.clipboard.history.ClipboardHistoryRepository
import com.skeinlink.features.clipboard.history.ClipboardSource
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import java.io.File
import java.io.IOException
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference

private val Context.clipboardOutboxDataStore by preferencesDataStore(name = "clipboard_outbox")
private val SESSION_ID_KEY = stringPreferencesKey("session_id")
private val CONTENT_TYPE_KEY = stringPreferencesKey("content_type")
private val TEXT_KEY = stringPreferencesKey("text")
private val IMAGE_FILE_KEY = stringPreferencesKey("image_file")
private val IMAGE_MIME_TYPE_KEY = stringPreferencesKey("image_mime_type")
private val EVENT_ID_KEY = stringPreferencesKey("event_id")
private val TIMESTAMP_KEY = longPreferencesKey("timestamp")
private const val CONTENT_TYPE_TEXT = "text"
private const val CONTENT_TYPE_IMAGE = "image"
private const val IMAGE_DIRECTORY = "clipboard_outbox_images"
private const val TAG = "ClipboardOutbox"

data class ClipboardOutboxEvent(
    val content: ClipboardContent,
    val eventId: String,
    val timestamp: Long,
) {
    constructor(text: String, eventId: String, timestamp: Long) :
        this(ClipboardContent.Text(text), eventId, timestamp)

    val text: String
        get() = (content as? ClipboardContent.Text)?.value.orEmpty()
}

@Suppress("TooManyFunctions")
class ClipboardOutbox(
    private val context: Context,
    private val idGenerator: () -> String = { UUID.randomUUID().toString() },
    private val clock: () -> Long = { System.currentTimeMillis() },
    backgroundDispatcher: CoroutineDispatcher = Dispatchers.IO,
    private val historyRecorder: suspend (ClipboardOutboxEvent) -> Unit = {},
) {
    private val scope = CoroutineScope(SupervisorJob() + backgroundDispatcher)
    private val historyScope = CoroutineScope(SupervisorJob() + backgroundDispatcher.limitedParallelism(1))
    private val historyJobs = ConcurrentHashMap.newKeySet<Job>()
    private val sessionActive = AtomicBoolean(false)
    private val latestAcceptedChangeId = AtomicLong(0L)
    private val latestOfferSequence = AtomicLong(0L)
    private val sessionGeneration = AtomicLong(0L)
    private val latestPersistJob = AtomicReference<Job?>(null)

    fun offer(change: LocalClipboardChange) {
        if (!sessionActive.get()) return
        if (!accept(change)) return
        val event = newEvent(change.content)
        enqueueHistory(event)
        enqueuePersist(event)
    }

    internal suspend fun offerForTesting(text: String) {
        if (text.isBlank()) return
        persist(newEvent(ClipboardContent.Text(text)), sessionGeneration.get(), latestOfferSequence.incrementAndGet())
    }

    internal suspend fun offerImageForTesting(
        data: ByteArray,
        mimeType: String,
    ) {
        val content = ClipboardContent.Image(data, mimeType)
        if (content.isEmpty()) return
        persist(newEvent(content), sessionGeneration.get(), latestOfferSequence.incrementAndGet())
    }

    internal suspend fun offerChangeForTesting(change: LocalClipboardChange) {
        if (!sessionActive.get()) return
        if (!accept(change)) return
        val event = newEvent(change.content)
        historyRecorder(event)
        persist(event, sessionGeneration.get(), latestOfferSequence.incrementAndGet())
    }

    private fun accept(change: LocalClipboardChange): Boolean {
        if (change.content.isEmpty()) return false
        var accepted = false
        while (!accepted) {
            val previous = latestAcceptedChangeId.get()
            if (change.changeId <= previous) break
            accepted = latestAcceptedChangeId.compareAndSet(previous, change.changeId)
        }
        return accepted
    }

    private fun newEvent(content: ClipboardContent): ClipboardOutboxEvent =
        ClipboardOutboxEvent(content = content, eventId = idGenerator(), timestamp = clock())

    private fun enqueuePersist(event: ClipboardOutboxEvent) {
        val generation = sessionGeneration.get()
        val sequence = latestOfferSequence.incrementAndGet()
        val job =
            scope.launch(start = CoroutineStart.LAZY) {
                persist(event, generation, sequence)
            }
        latestPersistJob.set(job)
        job.start()
    }

    private fun enqueueHistory(event: ClipboardOutboxEvent) {
        val generation = sessionGeneration.get()
        val job =
            historyScope.launch(start = CoroutineStart.LAZY) {
                if (sessionActive.get() && generation == sessionGeneration.get()) {
                    historyRecorder(event)
                }
            }
        historyJobs.add(job)
        job.invokeOnCompletion { historyJobs.remove(job) }
        job.start()
    }

    @Suppress("CyclomaticComplexMethod", "ReturnCount")
    private suspend fun persist(
        event: ClipboardOutboxEvent,
        generation: Long,
        sequence: Long,
    ) {
        if (!sessionActive.get()) return
        if (generation != sessionGeneration.get() || sequence != latestOfferSequence.get()) return
        val imageFileName =
            (event.content as? ClipboardContent.Image)?.let { content ->
                writeImageFile(event.eventId, content.data) ?: return
            }
        if (!sessionActive.get() || generation != sessionGeneration.get() || sequence != latestOfferSequence.get()) {
            imageFileName?.let(::deleteImageFile)
            return
        }
        var committed = false
        context.clipboardOutboxDataStore.edit { prefs ->
            if (!sessionActive.get()) return@edit
            if (generation != sessionGeneration.get() || sequence != latestOfferSequence.get()) return@edit
            if (prefs[SESSION_ID_KEY] == null) return@edit
            when (val content = event.content) {
                is ClipboardContent.Text -> {
                    prefs[CONTENT_TYPE_KEY] = CONTENT_TYPE_TEXT
                    prefs[TEXT_KEY] = content.value
                    prefs.remove(IMAGE_FILE_KEY)
                    prefs.remove(IMAGE_MIME_TYPE_KEY)
                }
                is ClipboardContent.Image -> {
                    prefs[CONTENT_TYPE_KEY] = CONTENT_TYPE_IMAGE
                    prefs[IMAGE_FILE_KEY] = checkNotNull(imageFileName)
                    prefs[IMAGE_MIME_TYPE_KEY] = content.mimeType
                    prefs.remove(TEXT_KEY)
                }
            }
            prefs[EVENT_ID_KEY] = event.eventId
            prefs[TIMESTAMP_KEY] = event.timestamp
            committed = true
        }
        if (!committed) {
            imageFileName?.let(::deleteImageFile)
            return
        }
        cleanupImageFiles(keep = imageFileName)
    }

    internal suspend fun awaitPendingWritesForTesting() {
        var observed = latestPersistJob.get()
        while (observed != null) {
            val completed = observed
            completed.join()
            observed = latestPersistJob.get().takeUnless { it === completed }
        }
        awaitHistoryWrites()
    }

    private suspend fun awaitHistoryWrites() {
        while (true) {
            val pending = historyJobs.toList()
            if (pending.isEmpty()) return
            pending.joinAll()
        }
    }

    val currentEvent: Flow<ClipboardOutboxEvent?> =
        context.clipboardOutboxDataStore.data
            .map { prefs ->
                if (prefs[SESSION_ID_KEY] == null) return@map null
                val content = prefs.decodeContent() ?: return@map null
                val eventId = prefs[EVENT_ID_KEY] ?: return@map null
                val timestamp = prefs[TIMESTAMP_KEY] ?: return@map null
                ClipboardOutboxEvent(content, eventId, timestamp)
            }.distinctUntilChanged()

    suspend fun startNewSession() {
        sessionActive.set(false)
        sessionGeneration.incrementAndGet()
        awaitHistoryWrites()
        context.clipboardOutboxDataStore.edit { prefs ->
            prefs[SESSION_ID_KEY] = idGenerator()
            prefs.remove(CONTENT_TYPE_KEY)
            prefs.remove(TEXT_KEY)
            prefs.remove(IMAGE_FILE_KEY)
            prefs.remove(IMAGE_MIME_TYPE_KEY)
            prefs.remove(EVENT_ID_KEY)
            prefs.remove(TIMESTAMP_KEY)
        }
        cleanupImageFiles(keep = null)
        sessionActive.set(true)
    }

    suspend fun ensureSession() {
        context.clipboardOutboxDataStore.edit { prefs ->
            if (prefs[SESSION_ID_KEY] == null) {
                prefs[SESSION_ID_KEY] = idGenerator()
            }
        }
        sessionActive.set(true)
    }

    suspend fun clear() {
        sessionActive.set(false)
        sessionGeneration.incrementAndGet()
        awaitHistoryWrites()
        context.clipboardOutboxDataStore.edit { it.clear() }
        cleanupImageFiles(keep = null)
    }

    private fun androidx.datastore.preferences.core.Preferences.decodeContent(): ClipboardContent? =
        when (this[CONTENT_TYPE_KEY]) {
            CONTENT_TYPE_IMAGE -> {
                val fileName = this[IMAGE_FILE_KEY] ?: return null
                val mimeType = this[IMAGE_MIME_TYPE_KEY] ?: return null
                readImageFile(fileName, mimeType)
            }
            CONTENT_TYPE_TEXT, null -> this[TEXT_KEY]?.let(ClipboardContent::Text)?.takeUnless { it.isEmpty() }
            else -> null
        }

    private fun writeImageFile(
        eventId: String,
        data: ByteArray,
    ): String? =
        try {
            val directory = imageDirectory().apply { mkdirs() }
            val fileName = "${eventId.sha256Hex()}.bin"
            val destination = File(directory, fileName)
            val temporary = File(directory, "$fileName.tmp")
            temporary.outputStream().use { it.write(data) }
            if (destination.exists() && !destination.delete()) {
                throw IOException("Could not replace ${destination.name}")
            }
            if (!temporary.renameTo(destination)) {
                temporary.delete()
                throw IOException("Could not publish ${destination.name}")
            }
            fileName
        } catch (e: IOException) {
            Log.w(TAG, "Could not persist clipboard image", e)
            null
        }

    private fun readImageFile(
        fileName: String,
        mimeType: String,
    ): ClipboardContent.Image? {
        if (!fileName.matches(IMAGE_FILE_NAME_REGEX)) return null
        return try {
            val file = File(imageDirectory(), fileName)
            if (file.isFile && file.length() in 1..MAX_CLIPBOARD_IMAGE_BYTES.toLong()) {
                ClipboardContent.Image(file.readBytes(), mimeType).takeUnless { it.isEmpty() }
            } else {
                null
            }
        } catch (e: IOException) {
            Log.w(TAG, "Could not read persisted clipboard image", e)
            null
        }
    }

    private fun cleanupImageFiles(keep: String?) {
        imageDirectory().listFiles()?.forEach { file ->
            if (file.name != keep && !file.delete()) {
                Log.w(TAG, "Could not remove stale clipboard image ${file.name}")
            }
        }
    }

    private fun deleteImageFile(fileName: String) {
        File(imageDirectory(), fileName).delete()
    }

    private fun imageDirectory(): File = File(context.filesDir, IMAGE_DIRECTORY)

    companion object {
        @SuppressLint("StaticFieldLeak")
        @Volatile
        private var instance: ClipboardOutbox? = null

        fun getInstance(context: Context): ClipboardOutbox =
            instance ?: synchronized(this) {
                val appContext = context.applicationContext
                instance ?: ClipboardOutbox(
                    context = appContext,
                    historyRecorder = { event ->
                        val repository =
                            ClipboardHistoryRepository.getInstance(
                                appContext,
                                ClipboardHistoryRepository.selectedNamespace.value,
                            )
                        when (val content = event.content) {
                            is ClipboardContent.Text ->
                                repository.addEntry(
                                    text = content.value,
                                    source = ClipboardSource.LOCAL,
                                    eventId = event.eventId,
                                    createdAt = event.timestamp,
                                )
                            is ClipboardContent.Image ->
                                repository.addImageEntry(
                                    data = content.data,
                                    mimeType = content.mimeType,
                                    source = ClipboardSource.LOCAL,
                                    eventId = event.eventId,
                                    createdAt = event.timestamp,
                                )
                        }
                    },
                ).also { instance = it }
            }

        internal fun resetForTesting() {
            instance = null
        }
    }
}

private val IMAGE_FILE_NAME_REGEX = Regex("[0-9a-f]{64}\\.bin")

private fun String.sha256Hex(): String =
    java.security.MessageDigest
        .getInstance("SHA-256")
        .digest(toByteArray())
        .joinToString(separator = "") { byte -> "%02x".format(byte) }
