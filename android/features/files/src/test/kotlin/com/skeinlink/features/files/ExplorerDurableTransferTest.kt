package com.skeinlink.features.files

import android.content.Context
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URL
import java.nio.file.Files

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ExplorerDurableTransferTest {
    private val context: Context = RuntimeEnvironment.getApplication()
    private val peerA = DeviceInfo("peer-a", "WinA", DeviceType.WINDOWS, "127.0.0.1", 57997, "aa", 1, 1, false)
    private val peerB = DeviceInfo("peer-b", "WinB", DeviceType.WINDOWS, "127.0.0.1", 57997, "bb", 1, 1, false)

    @Test
    fun `explorer upload rejects existing target name without creating numbered duplicate`() {
        val dir = Files.createTempDirectory("skein-exp-conflict").toFile()
        try {
            val existing = dir.resolve("photo.bin").apply { writeText("original") }
            val factory =
                BrowserUploadDestinationFactory(
                    contextProvider = { context },
                    hasAllFilesAccess = { true },
                    resolveDirectory = { dir },
                )
            val err =
                runCatching {
                    factory.create("dir-1", "photo.bin", "application/octet-stream", "tx-1", 10, false)
                }.exceptionOrNull()
            assertEquals("name_already_exists", err?.message)
            assertEquals("original", existing.readText())
            assertEquals(listOf("photo.bin"), dir.list()?.toList())
        } finally {
            dir.deleteRecursively()
        }
    }

    @Test
    fun `corrupted explorer partial checkpoint fails without silent restart and deletes damaged part`() {
        val dir = Files.createTempDirectory("skein-exp-corrupt").toFile()
        try {
            val ledger = IncomingTransferLedger(dir.resolve("ledger.bin"))
            val storage = FileTransferStorage(context)
            val staging = dir.resolve(".tx-corrupt.skeinpart").apply { writeBytes(byteArrayOf(1, 2, 3, 4)) }
            val target = dir.resolve("report.bin")
            val offer = Message.FileOffer("tx-corrupt", "report.bin", "application/octet-stream", 10, "tok", 57997)
            ledger.begin(
                partialRecord(
                    transferId = "tx-corrupt",
                    requestId = "explorer-1",
                    peerId = peerA.id,
                    staging = staging,
                    target = target,
                    sizeBytes = 10,
                    confirmedOffset = 4,
                    prefixSha256 = sha256Hex(byteArrayOf(1, 2, 3, 4).inputStream()),
                ),
            )
            staging.writeBytes(byteArrayOf(1, 9, 3, 4))

            val res =
                resolveIncomingTransfer(
                    ledger = ledger,
                    storage = storage,
                    offer = offer,
                    device = peerA,
                    kind = IncomingTransferKind.STORAGE_UPLOAD,
                    requestId = "explorer-2",
                    destinationDirectoryId = "dir-1",
                    createDestination = { error("must not recreate") },
                )
            assertEquals(false, res.terminalSuccess)
            assertEquals("corrupted_checkpoint", res.terminalError)
            assertFalse(staging.exists())
            assertEquals(IncomingTransferState.FAILED, ledger.record("tx-corrupt")?.state)
        } finally {
            dir.deleteRecursively()
        }
    }

    @Test
    fun `user file appearing at target during disconnect prevents overwrite and clears staging`() {
        val dir = Files.createTempDirectory("skein-exp-target-race").toFile()
        try {
            val ledger = IncomingTransferLedger(dir.resolve("ledger.bin"))
            val storage = FileTransferStorage(context)
            val staging = dir.resolve(".tx-race.skeinpart").apply { writeBytes(byteArrayOf(5, 6, 7, 8)) }
            val target = dir.resolve("doc.bin")
            val offer = Message.FileOffer("tx-race", "doc.bin", "application/octet-stream", 10, "tok", 57997)
            ledger.begin(
                partialRecord(
                    transferId = "tx-race",
                    requestId = "explorer-1",
                    peerId = peerA.id,
                    staging = staging,
                    target = target,
                    sizeBytes = 10,
                    confirmedOffset = 4,
                    prefixSha256 = sha256Hex(byteArrayOf(5, 6, 7, 8).inputStream()),
                ),
            )
            target.writeText("user-created-after-disconnect")

            val res =
                resolveIncomingTransfer(
                    ledger = ledger,
                    storage = storage,
                    offer = offer,
                    device = peerA,
                    kind = IncomingTransferKind.STORAGE_UPLOAD,
                    requestId = "explorer-2",
                    destinationDirectoryId = "dir-1",
                    createDestination = { error("must not recreate") },
                )
            assertEquals(false, res.terminalSuccess)
            assertEquals("name_already_exists", res.terminalError)
            assertEquals("user-created-after-disconnect", target.readText())
            assertFalse(staging.exists())
        } finally {
            dir.deleteRecursively()
        }
    }

    @Test
    fun `different peer cannot resume transfer and lost ack recovers publishing`() {
        val dir = Files.createTempDirectory("skein-exp-peer-pub").toFile()
        try {
            val payload = "complete payload bytes".toByteArray()
            val digest = sha256Hex(payload.inputStream())
            val ledger = IncomingTransferLedger(dir.resolve("ledger.bin"))
            val storage = FileTransferStorage(context)
            val staging = dir.resolve(".tx-pub.skeinpart").apply { writeBytes(payload) }
            val target = dir.resolve("final.bin")
            val offer =
                Message.FileOffer(
                    "tx-pub",
                    "final.bin",
                    "application/octet-stream",
                    payload.size.toLong(),
                    "tok",
                    57997,
                )
            ledger.begin(
                partialRecord(
                    "tx-pub",
                    "explorer-1",
                    peerA.id,
                    staging,
                    target,
                    payload.size.toLong(),
                    payload.size.toLong(),
                    digest,
                    expectedSha256 = digest,
                ),
            )
            ledger.markPublishing("tx-pub")

            val wrongPeer = resolveUpload(ledger, storage, offer, peerB, "explorer-2")
            assertEquals(false, wrongPeer.terminalSuccess)
            assertEquals("transfer_conflict", wrongPeer.terminalError)

            val recovered = resolveUpload(ledger, storage, offer, peerA, "explorer-3")
            assertEquals(true, recovered.terminalSuccess)
            assertTrue(target.exists())
            assertFalse(staging.exists())
            assertArrayEquals(payload, target.readBytes())
            assertEquals(IncomingTransferState.COMPLETED, ledger.record("tx-pub")?.state)

            val replay = resolveUpload(ledger, storage, offer, peerA, "explorer-4")
            assertEquals(true, replay.terminalSuccess)
            assertEquals(listOf("final.bin", "ledger.bin"), dir.list()?.sorted())
        } finally {
            dir.deleteRecursively()
        }
    }

    @Test
    fun `version conflict preserves original and cleanup removes stale skein tmp after ttl`() {
        val dir = Files.createTempDirectory("skein-exp-replace").toFile()
        try {
            var now = 1_700_000_000_000L
            val ledger = IncomingTransferLedger(dir.resolve("ledger.bin"), nowProvider = { now })
            val target = dir.resolve("notes.txt").apply { writeText("v2-user-modified") }
            val staged = seedStaleReplaceTemp(ledger, dir, now)
            val ops =
                AndroidFileOperations(
                    hasAllFilesAccess = { true },
                    resolveFile = { error("unused") },
                    resolveMutableNode = { id -> if (id == "t") target else staged },
                )
            val result =
                ops.mutate(
                    Message.StorageMutationRequest(
                        requestId = "req-1",
                        action = "replace",
                        entryIds = listOf("t", "s"),
                        destinationDirectoryId = "",
                        newName = "1:1",
                    ),
                )
            assertFalse(result.success)
            assertEquals("version_conflict", result.error)
            assertEquals("v2-user-modified", target.readText())

            now += STALE_REPLACE_TEMP_MILLIS + 1_000L
            cleanupAndroidTransfers(context, ledger, activeIds = emptySet(), nowMillis = now)
            assertFalse(staged.exists())
            assertEquals("v2-user-modified", target.readText())
        } finally {
            dir.deleteRecursively()
        }
    }

    @Test
    fun `cleanup removes expired failed and stale temps while protecting active and originals`() {
        val dir = Files.createTempDirectory("skein-exp-cleanup").toFile()
        try {
            var now = 1_700_000_000_000L
            val ledger = IncomingTransferLedger(dir.resolve("ledger.bin"), nowProvider = { now })
            val userOriginal = dir.resolve("important.txt").apply { writeText("keep") }
            val activePart = seedPartial(ledger, dir, "tx-active", "a.bin", now)
            val freshPart = seedPartial(ledger, dir, "tx-fresh", "b.bin", now)
            val expiredPart =
                seedPartial(ledger, dir, "tx-expired", "c.bin", now - EXPLORER_LEDGER_RETENTION_MILLIS - 1_000L)
            val failedPart = seedPartial(ledger, dir, "tx-failed", "d.bin", now)
            ledger.terminate("tx-failed", IncomingTransferState.FAILED, "err")
            val symlinkPart = dir.resolve(".tx-symlink.skeinpart")
            Files.createSymbolicLink(symlinkPart.toPath(), userOriginal.toPath())
            ledger.begin(
                partialRecord(
                    "tx-symlink",
                    "explorer-5",
                    peerA.id,
                    symlinkPart,
                    dir.resolve("e.bin"),
                    10,
                    1,
                    EMPTY_SHA256,
                    now,
                ),
            )
            ledger.terminate("tx-symlink", IncomingTransferState.CANCELLED, "cancelled")
            val staleReplaceTmp = seedStaleReplaceTemp(ledger, dir, now - STALE_REPLACE_TEMP_MILLIS - 1_000L)

            now += 2L * STALE_REPLACE_TEMP_MILLIS
            val summary = cleanupAndroidTransfers(context, ledger, activeIds = setOf("tx-active"), nowMillis = now)
            assertTrue(activePart.exists() && freshPart.exists() && userOriginal.exists())
            assertFalse(expiredPart.exists() || failedPart.exists() || staleReplaceTmp.exists())
            assertEquals("keep", userOriginal.readText())
            assertTrue(Files.isSymbolicLink(symlinkPart.toPath()))
            assertEquals(1, summary.prunedLedgerRecords)
            assertTrue(summary.deletedStagingFiles >= 3)
            assertNotNull(ledger.record("tx-fresh"))
            assertNull(ledger.record("tx-expired"))

            val removed = ledger.removeMatching { it.peerId == peerA.id && it.transferId != "tx-active" }
            cleanupRemovedTransferRecords(removed, activeIds = setOf("tx-active"))
            assertFalse(freshPart.exists())
            assertTrue(activePart.exists())
        } finally {
            dir.deleteRecursively()
        }
    }

    private fun resolveUpload(
        ledger: IncomingTransferLedger,
        storage: FileTransferStorage,
        offer: Message.FileOffer,
        device: DeviceInfo,
        requestId: String,
    ) = resolveIncomingTransfer(
        ledger = ledger,
        storage = storage,
        offer = offer,
        device = device,
        kind = IncomingTransferKind.STORAGE_UPLOAD,
        requestId = requestId,
        destinationDirectoryId = "dir-1",
        createDestination = { error("must not recreate") },
    )

    private fun seedPartial(
        ledger: IncomingTransferLedger,
        dir: File,
        id: String,
        targetName: String,
        timestamp: Long,
    ): File {
        val part = dir.resolve(".$id.skeinpart").apply { writeText("p") }
        ledger.begin(
            partialRecord(id, "explorer-$id", peerA.id, part, dir.resolve(targetName), 10, 1, EMPTY_SHA256, timestamp),
        )
        return part
    }

    private fun seedStaleReplaceTemp(
        ledger: IncomingTransferLedger,
        dir: File,
        timestamp: Long,
    ): File {
        val stale = dir.resolve("skein-0123456789abcdef0123456789abcdef.tmp").apply { writeText("tmp") }
        val tmpDigest = sha256Hex("tmp".byteInputStream())
        ledger.begin(
            partialRecord(
                "tx-replace-tmp",
                "explorer-6",
                peerA.id,
                dir.resolve(".tx-replace-tmp.skeinpart"),
                stale,
                3,
                3,
                tmpDigest,
                timestamp,
                expectedSha256 = tmpDigest,
            ),
        )
        ledger.markPublishing("tx-replace-tmp")
        ledger.complete("tx-replace-tmp", stale.toURI().toString())
        return stale
    }

    @Test
    fun `enospc error is classified as non-retryable local failure`() {
        val error = IOException("write failed: ENOSPC (No space left on device)")
        assertEquals(FileTransferFailure.LOCAL, classifyFileTransferFailure(error))
        assertFalse(isRetryableTransferFailure(error))
    }

    @Test
    fun `cancellation during download flushes verified checkpoint before aborting`() =
        runTest {
            val payload = ByteArray(16_384) { (it % 251).toByte() }
            val digest = sha256Hex(payload.inputStream())
            val output = ByteArrayOutputStream()
            val control = FileTransferControl()
            var savedOffset = 0L
            var savedPrefix = EMPTY_SHA256
            val client =
                FileTransferClient(peerA) { _, _ ->
                    CancelAfterFirstChunkConnection(payload, digest, control)
                }

            val caught =
                runCatching {
                    client.download(
                        token = "tok",
                        serverPort = 57997,
                        expectedSize = payload.size.toLong(),
                        output = output,
                        control = control,
                        onCheckpoint = { offset, hash ->
                            savedOffset = offset
                            savedPrefix = hash
                        },
                        onProgress = {},
                    )
                }.exceptionOrNull()
            assertTrue(caught is CancellationException)
            assertEquals(4096L, savedOffset)
            assertEquals(sha256Hex(payload.copyOf(4096).inputStream()), savedPrefix)
        }

    private fun partialRecord(
        transferId: String,
        requestId: String,
        peerId: String,
        staging: File,
        target: File,
        sizeBytes: Long,
        confirmedOffset: Long,
        prefixSha256: String,
        timestamp: Long = System.currentTimeMillis(),
        expectedSha256: String? = null,
    ) = IncomingTransferRecord(
        transferId = transferId,
        kind = IncomingTransferKind.STORAGE_UPLOAD,
        requestId = requestId,
        destinationDirectoryId = "dir-1",
        fileName = target.name,
        mimeType = "application/octet-stream",
        sizeBytes = sizeBytes,
        peerId = peerId,
        destination =
            TransferDestinationDescriptor(
                kind = TransferDestinationKind.FILESYSTEM,
                stagingLocator = staging.absolutePath,
                folderLocator =
                    target.parentFile
                        ?.toURI()
                        ?.toString()
                        .orEmpty(),
                targetLocator = target.absolutePath,
            ),
        ownerGeneration = "gen-1",
        expectedSha256 = expectedSha256,
        confirmedOffset = confirmedOffset,
        prefixSha256 = prefixSha256,
        state = IncomingTransferState.PARTIAL,
        terminalSuccess = null,
        terminalError = null,
        publishedUri = null,
        createdAt = timestamp,
        updatedAt = timestamp,
    )

    private class CancelAfterFirstChunkConnection(
        private val bytes: ByteArray,
        private val fullDigest: String,
        private val control: FileTransferControl,
    ) : HttpURLConnection(URL("https://localhost/test")) {
        override fun connect() = Unit

        override fun disconnect() = Unit

        override fun usingProxy() = false

        override fun getResponseCode(): Int = HTTP_OK

        override fun getContentLengthLong(): Long = bytes.size.toLong()

        override fun getHeaderField(name: String): String? =
            when (name) {
                "X-Skein-SHA256" -> fullDigest
                "X-Skein-Prefix-SHA256" -> EMPTY_SHA256
                else -> null
            }

        override fun getInputStream(): InputStream =
            object : InputStream() {
                private var sent = false

                override fun read(): Int = -1

                override fun read(
                    buffer: ByteArray,
                    off: Int,
                    len: Int,
                ): Int {
                    if (!sent) {
                        sent = true
                        val count = minOf(len, 4096)
                        System.arraycopy(bytes, 0, buffer, off, count)
                        control.closeRoute()
                        return count
                    }
                    return -1
                }
            }
    }
}
