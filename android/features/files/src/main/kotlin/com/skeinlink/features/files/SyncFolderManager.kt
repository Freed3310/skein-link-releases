package com.skeinlink.features.files

import android.content.Context
import android.net.Uri
import android.util.Log
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.carriesBulkPayload
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.File
import java.io.FileOutputStream
import java.util.UUID
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference
import java.util.zip.ZipEntry
import java.util.zip.ZipFile
import java.util.zip.ZipOutputStream

const val SYNC_FOLDER_PACKAGE_MIME = "application/x-skein-folder-sync"
const val SYNC_FOLDER_PACKAGE_EXTENSION = ".skeinsync"
private const val TAG = "SyncFolder"
private const val MANIFEST_ENTRY = "manifest.cbor"
private const val PAYLOAD_PREFIX = "payload/"
private const val MAX_BATCH_ENTRIES = 100
private const val MAX_MANIFEST_BYTES = 2 * 1024 * 1024
private const val MAX_PACKAGE_BYTES = 2L * 1024 * 1024 * 1024
private const val TOMBSTONE_RETENTION_MS = 30L * 24 * 60 * 60 * 1_000

data class SyncFolderStatus(
    val enabled: Boolean = false,
    val syncing: Boolean = false,
    val pendingChanges: Int = 0,
    val lastSyncedAt: Long? = null,
    val error: String? = null,
)

@Suppress("TooManyFunctions")
class SyncFolderManager internal constructor(
    private val context: Context,
    private val upload: (suspend (DeviceInfo, File, String) -> Unit)? = null,
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
) {
    private val settings = SyncFolderSettingsStore.getInstance(context)
    private var namespace: String? = null

    @Volatile private var selectedPeerId: String? = null
    private val root get() = context.filesDir.resolve(namespace?.let { "sync-folder-$it" } ?: "sync-folder")
    private val baselineFile get() = root.resolve("baseline.cbor")
    private val outgoing get() = root.resolve("outgoing")
    private val preferences = context.getSharedPreferences("sync_folder_ledger", Context.MODE_PRIVATE)
    private val batchLedgerKey get() = namespace?.let { "applied_batches/$it" } ?: "applied_batches"
    private val stateLock = Mutex()
    private val selectionScope = CoroutineScope(SupervisorJob() + ioDispatcher)
    private val requestedGeneration = AtomicLong()
    private val activeUpload = AtomicReference<FileTransferControl?>(null)
    private val committedGeneration = MutableStateFlow(0L)
    private val mutableStatus = MutableStateFlow(SyncFolderStatus(enabled = settings.settings.value.enabled))
    val status: StateFlow<SyncFolderStatus> = mutableStatus
    private val changes = Channel<Unit>(Channel.CONFLATED)

    fun interruptActiveUpload() {
        activeUpload.get()?.closeRoute()
    }

    suspend fun selectPair(
        peerId: String,
        namespace: String?,
    ) {
        if (selectedPeerId == peerId && this.namespace == namespace) return
        val generation = requestedGeneration.incrementAndGet()
        stateLock.withLock {
            this.namespace = namespace
            this.selectedPeerId = peerId
            settings.selectPair(namespace)
            mutableStatus.value = SyncFolderStatus(enabled = settings.settings.value.enabled)
            committedGeneration.value = generation
        }
    }

    suspend fun run(
        device: DeviceInfo,
        originDeviceId: String,
        activeTransport: Flow<TransportKind?>,
    ) {
        combine(settings.settings, activeTransport, committedGeneration) { folder, transport, generation ->
            Triple(folder, transport, generation)
        }.distinctUntilChanged().collectLatest { (folder, transport, generation) ->
            if (generation != requestedGeneration.get() || folder != settings.settings.value) return@collectLatest
            updateStatus(generation) { it.copy(enabled = folder.enabled) }
            if (folder.enabled && transport?.carriesBulkPayload == true) {
                syncUntilConnectionChanges(device, originDeviceId, folder, generation)
            }
        }
    }

    suspend fun applyPackage(
        packageFile: File,
        peerName: String,
        peerId: String? = null,
    ): Boolean {
        val generation = committedGeneration.value
        val folder = settings.settings.value
        return withContext(ioDispatcher) {
            stateLock.withLock {
                ensureCurrent(generation)
                if (peerId != null && selectedPeerId != peerId) return@withLock false
                check(root.isDirectory || root.mkdirs())
                val treeUri = folder.treeUri?.let(Uri::parse) ?: return@withLock false
                val packageData = readPackage(packageFile)
                if (packageData.manifest.batchId in appliedBatchIds()) return@withLock true
                val documents = SyncFolderDocuments(context, treeUri)
                val baseline = loadBaseline().toMutableMap()
                documents.applyBatch(checkCurrent = { ensureCurrent(generation) }) {
                    ZipFile(packageFile).use { archive ->
                        var payloadIndex = 0
                        packageData.manifest.entries.forEach { entry ->
                            ensureCurrent(generation)
                            val payload =
                                if (entry.deleted) {
                                    null
                                } else {
                                    val zipEntry = requireNotNull(archive.getEntry("$PAYLOAD_PREFIX${payloadIndex++}"))
                                    archive.getInputStream(zipEntry)
                                }
                            payload.use { input ->
                                if (documents.apply(entry, input, peerName)) {
                                    baseline[entry.relativePath] = entry
                                }
                            }
                        }
                    }
                }
                ensureCurrent(generation)
                persistBaseline(baseline.values)
                rememberApplied(packageData.manifest.batchId)
                updateStatus(generation) { it.copy(lastSyncedAt = System.currentTimeMillis(), error = null) }
                changes.trySend(Unit)
                true
            }
        }
    }

    fun selectDirectory(uri: Uri) = changeFolder { settings.selectDirectory(uri) }

    fun disable() = changeFolder(settings::disable)

    private fun changeFolder(updateSettings: () -> Unit): kotlinx.coroutines.Job {
        val generation = requestedGeneration.incrementAndGet()
        interruptActiveUpload()
        return selectionScope.launch {
            stateLock.withLock {
                if (generation != requestedGeneration.get()) return@withLock
                try {
                    updateSettings()
                    baselineFile.delete()
                    outgoing.listFiles().orEmpty().forEach(File::delete)
                    preferences.edit().remove(batchLedgerKey).apply()
                    mutableStatus.value = SyncFolderStatus(enabled = settings.settings.value.enabled)
                } catch (
                    @Suppress("TooGenericExceptionCaught") error: Exception,
                ) {
                    Log.w(TAG, "Could not change synchronized folder", error)
                    if (generation == requestedGeneration.get()) {
                        mutableStatus.value = mutableStatus.value.copy(error = error.message)
                    }
                } finally {
                    if (generation == requestedGeneration.get()) committedGeneration.value = generation
                }
            }
        }
    }

    private fun updateStatus(
        generation: Long,
        update: (SyncFolderStatus) -> SyncFolderStatus,
    ) {
        mutableStatus.update { value ->
            if (generation == requestedGeneration.get() &&
                generation == committedGeneration.value
            ) {
                update(value)
            } else {
                value
            }
        }
    }

    private fun ensureCurrent(generation: Long) {
        if (generation != requestedGeneration.get() || generation != committedGeneration.value) {
            throw CancellationException("Synchronized folder changed")
        }
    }

    private suspend fun syncUntilConnectionChanges(
        device: DeviceInfo,
        originDeviceId: String,
        folder: SyncFolderSettings,
        generation: Long,
    ) {
        val observer =
            SyncFolderChangeObserver(context.contentResolver, Uri.parse(requireNotNull(folder.treeUri))) {
                changes.trySend(Unit)
            }
        try {
            SyncFolderPoller().run(changes) {
                syncPass(device, originDeviceId, folder, generation)
            }
        } finally {
            observer.close()
            updateStatus(generation) { it.copy(syncing = false) }
        }
    }

    private suspend fun syncPass(
        device: DeviceInfo,
        originDeviceId: String,
        folder: SyncFolderSettings,
        generation: Long,
    ): SyncFolderPass =
        try {
            if (syncOnce(device, originDeviceId, folder, generation)) SyncFolderPass.SENT else SyncFolderPass.IDLE
        } catch (error: CancellationException) {
            throw error
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            Log.w(TAG, "Folder synchronization failed", error)
            ensureCurrent(generation)
            updateStatus(generation) { it.copy(syncing = false, error = error.message ?: "sync_failed") }
            SyncFolderPass.RETRY
        }

    private suspend fun syncOnce(
        device: DeviceInfo,
        originDeviceId: String,
        folder: SyncFolderSettings,
        generation: Long,
    ) = withContext(ioDispatcher) {
        ensureCurrent(generation)
        updateStatus(generation) { it.copy(syncing = true, error = null) }
        val pending =
            stateLock.withLock {
                ensureCurrent(generation)
                check(outgoing.isDirectory || outgoing.mkdirs())
                val file =
                    outgoing.listFiles().orEmpty().firstOrNull { it.name.endsWith(SYNC_FOLDER_PACKAGE_EXTENSION) }
                        ?: createPendingPackage(folder, originDeviceId)
                ensureCurrent(generation)
                file?.let { it to readPackage(it) }
            }
        ensureCurrent(generation)
        if (pending == null) {
            updateStatus(generation) { it.copy(syncing = false, pendingChanges = 0) }
            return@withContext false
        }
        val (pendingFile, packageData) = pending
        updateStatus(generation) { it.copy(pendingChanges = packageData.manifest.entries.size) }
        uploadPendingPackage(device, pendingFile, packageData.manifest.batchId, generation)
        stateLock.withLock {
            ensureCurrent(generation)
            val baseline = loadBaseline().toMutableMap()
            packageData.manifest.entries.forEach { entry ->
                baseline[entry.relativePath] = entry
            }
            persistBaseline(baseline.values)
            pendingFile.delete()
        }
        updateStatus(generation) {
            it.copy(
                syncing = false,
                pendingChanges = 0,
                lastSyncedAt = System.currentTimeMillis(),
                error = null,
            )
        }
        true
    }

    private suspend fun uploadPendingPackage(
        device: DeviceInfo,
        pending: File,
        batchId: String,
        generation: Long,
    ) {
        if (upload != null) {
            upload.invoke(device, pending, batchId)
            return
        }
        val job = currentCoroutineContext()[Job]
        val control =
            FileTransferControl().apply {
                routeCurrent = { job?.isActive == true && requestedGeneration.get() == generation }
            }
        activeUpload.set(control)
        try {
            FileTransferClient(device).upload(
                metadata = FileMetadata(pending.name, SYNC_FOLDER_PACKAGE_MIME, pending.length()),
                transferId = batchId,
                openInput = pending::inputStream,
                control = control,
                onProgress = {},
            )
        } finally {
            activeUpload.compareAndSet(control, null)
        }
    }

    private fun createPendingPackage(
        folder: SyncFolderSettings,
        originDeviceId: String,
    ): File? {
        val documents = SyncFolderDocuments(context, Uri.parse(requireNotNull(folder.treeUri)))
        val baseline = loadBaseline().toMutableMap()
        val current = documents.scan(baseline).associateBy(SyncDocument::relativePath)
        val detection = detectChanges(current, baseline)
        if (detection.changes.isEmpty()) {
            if (detection.metadataChanged) persistBaseline(baseline.values)
            return null
        }
        val selected = detection.changes.take(MAX_BATCH_ENTRIES)
        val manifest =
            Message.SyncFolderBatch(
                batchId = UUID.randomUUID().toString(),
                originDeviceId = originDeviceId,
                createdAt = System.currentTimeMillis(),
                entries = selected.map(Pair<Message.SyncFolderEntry, SyncDocument?>::first),
            )
        val target = outgoing.resolve("${manifest.batchId}$SYNC_FOLDER_PACKAGE_EXTENSION")
        writePackage(target, manifest, selected, documents)
        return target
    }

    private fun detectChanges(
        current: Map<String, SyncDocument>,
        baseline: MutableMap<String, Message.SyncFolderEntry>,
    ): ChangeDetection {
        var metadataChanged = false
        val changes = mutableListOf<Pair<Message.SyncFolderEntry, SyncDocument?>>()
        current.values.sortedBy(SyncDocument::relativePath).forEach { document ->
            val previous = baseline[document.relativePath]
            if (previous?.sha256 != document.sha256) {
                changes += Message.SyncFolderEntry(
                    relativePath = document.relativePath,
                    sizeBytes = document.sizeBytes,
                    modifiedAt = document.modifiedAt,
                    sha256 = document.sha256,
                    baseSha256 = previous?.sha256,
                    versionId = UUID.randomUUID().toString(),
                ) to document
            } else if (previous.sizeBytes != document.sizeBytes || previous.modifiedAt != document.modifiedAt) {
                baseline[document.relativePath] =
                    previous.copy(sizeBytes = document.sizeBytes, modifiedAt = document.modifiedAt)
                metadataChanged = true
            }
        }
        baseline.values
            .filter { !it.deleted && it.relativePath !in current }
            .sortedBy(Message.SyncFolderEntry::relativePath)
            .forEach { old ->
                changes +=
                    Message.SyncFolderEntry(
                        relativePath = old.relativePath,
                        sizeBytes = 0,
                        modifiedAt = System.currentTimeMillis(),
                        baseSha256 = old.sha256,
                        versionId = UUID.randomUUID().toString(),
                        deleted = true,
                    ) to null
            }
        return ChangeDetection(changes, metadataChanged)
    }

    private fun writePackage(
        target: File,
        manifest: Message.SyncFolderBatch,
        selected: List<Pair<Message.SyncFolderEntry, SyncDocument?>>,
        documents: SyncFolderDocuments,
    ) {
        try {
            writeArchive(
                target,
                manifest,
                selected.mapNotNull(Pair<Message.SyncFolderEntry, SyncDocument?>::second),
                documents,
            )
            check(target.length() <= MAX_PACKAGE_BYTES) { "Synchronized batch is too large" }
            readPackage(target)
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            target.delete()
            throw error
        }
    }

    private fun writeArchive(
        target: File,
        manifest: Message.SyncFolderBatch,
        payloads: List<SyncDocument>,
        documents: SyncFolderDocuments,
    ) {
        ZipOutputStream(FileOutputStream(target)).use { zip ->
            zip.putNextEntry(ZipEntry(MANIFEST_ENTRY))
            zip.write(MessageCodec.encode(manifest))
            zip.closeEntry()
            payloads.forEachIndexed { index, document ->
                zip.putNextEntry(ZipEntry("$PAYLOAD_PREFIX$index"))
                documents.open(document).use { it.copyTo(zip) }
                zip.closeEntry()
            }
        }
    }

    private fun readPackage(file: File): SyncPackage {
        check(file.isFile && file.length() in 1..MAX_PACKAGE_BYTES) { "Invalid sync package" }
        ZipFile(file).use { archive ->
            val all = archive.entries().asSequence().toList()
            check(all.size <= MAX_BATCH_ENTRIES + 1 && all.none { it.isDirectory }) { "Invalid sync archive" }
            check(all.map(ZipEntry::getName).toSet().size == all.size) { "Duplicate sync archive entry" }
            val manifestEntry = requireNotNull(archive.getEntry(MANIFEST_ENTRY)) { "Missing sync manifest" }
            check(manifestEntry.size in 1..MAX_MANIFEST_BYTES) { "Invalid sync manifest" }
            val bytes = archive.getInputStream(manifestEntry).use { it.readBytes() }
            check(bytes.size <= MAX_MANIFEST_BYTES) { "Sync manifest is too large" }
            val manifest = MessageCodec.decode(bytes) as? Message.SyncFolderBatch ?: error("Invalid sync manifest")
            validateManifest(manifest)
            val expected =
                buildSet {
                    add(MANIFEST_ENTRY)
                    repeat(manifest.entries.count { !it.deleted }) { add("$PAYLOAD_PREFIX$it") }
                }
            check(all.map(ZipEntry::getName).toSet() == expected) { "Unexpected sync archive entries" }
            var payloadIndex = 0
            manifest.entries.filterNot(Message.SyncFolderEntry::deleted).forEach { entry ->
                val payload = requireNotNull(archive.getEntry("$PAYLOAD_PREFIX${payloadIndex++}"))
                check(payload.size == entry.sizeBytes) { "Synchronized payload size mismatch" }
                val digest = archive.getInputStream(payload).use(::sha256Hex)
                check(digest == entry.sha256) { "Synchronized payload SHA-256 mismatch" }
            }
            return SyncPackage(manifest)
        }
    }

    private fun validateManifest(manifest: Message.SyncFolderBatch) {
        check(manifest.batchId.matches(Regex("[A-Za-z0-9-]{1,128}")))
        check(manifest.originDeviceId.isNotBlank() && manifest.originDeviceId.length <= 256)
        check(manifest.entries.size in 1..MAX_BATCH_ENTRIES)
        check(
            manifest.entries
                .map(Message.SyncFolderEntry::relativePath)
                .distinct()
                .size == manifest.entries.size,
        )
        var totalPayloadBytes = 0L
        manifest.entries.forEach { entry ->
            requireValidSyncPath(entry.relativePath)
            check(entry.versionId.matches(Regex("[A-Za-z0-9-]{1,128}")))
            check(entry.sizeBytes >= 0 && entry.modifiedAt >= 0)
            check(entry.deleted == (entry.sha256 == null))
            check(!entry.deleted || entry.sizeBytes == 0L)
            val sha256 = entry.sha256
            val baseSha256 = entry.baseSha256
            check(sha256 == null || sha256.matches(Regex("[0-9a-f]{64}")))
            check(baseSha256 == null || baseSha256.matches(Regex("[0-9a-f]{64}")))
            if (!entry.deleted) {
                totalPayloadBytes = Math.addExact(totalPayloadBytes, entry.sizeBytes)
                check(totalPayloadBytes <= MAX_PACKAGE_BYTES) { "Synchronized payload is too large" }
            }
        }
    }

    private fun loadBaseline(): Map<String, Message.SyncFolderEntry> =
        runCatching {
            val cutoff = System.currentTimeMillis() - TOMBSTONE_RETENTION_MS
            (MessageCodec.decode(baselineFile.readBytes()) as Message.SyncFolderBatch)
                .entries
                .filter { !it.deleted || it.modifiedAt >= cutoff }
                .associateBy { it.relativePath }
        }.getOrDefault(emptyMap())

    private fun persistBaseline(entries: Collection<Message.SyncFolderEntry>) {
        val document =
            Message.SyncFolderBatch(
                "baseline",
                "local",
                System.currentTimeMillis(),
                entries.sortedBy {
                    it.relativePath
                },
            )
        val temporary = root.resolve(".baseline.tmp")
        temporary.writeBytes(MessageCodec.encode(document))
        check(
            temporary.renameTo(baselineFile) ||
                temporary.copyTo(baselineFile, overwrite = true).let { temporary.delete() },
        )
    }

    private fun appliedBatchIds(): Set<String> = preferences.getStringSet(batchLedgerKey, emptySet()).orEmpty()

    private fun rememberApplied(batchId: String) {
        val retained = (appliedBatchIds().toList().takeLast(255) + batchId).toSet()
        preferences.edit().putStringSet(batchLedgerKey, retained).apply()
    }

    private data class SyncPackage(
        val manifest: Message.SyncFolderBatch,
    )

    private data class ChangeDetection(
        val changes: List<Pair<Message.SyncFolderEntry, SyncDocument?>>,
        val metadataChanged: Boolean,
    )

    companion object {
        @Volatile private var instance: SyncFolderManager? = null

        fun getInstance(context: Context): SyncFolderManager =
            instance ?: synchronized(this) {
                instance ?: SyncFolderManager(context.applicationContext).also { instance = it }
            }
    }
}
