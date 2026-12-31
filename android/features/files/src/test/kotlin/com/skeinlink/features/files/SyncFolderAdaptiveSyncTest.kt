package com.skeinlink.features.files

import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.TransportKind
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.io.IOException
import java.util.zip.ZipEntry
import java.util.zip.ZipFile
import java.util.zip.ZipOutputStream

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
@OptIn(ExperimentalCoroutinesApi::class)
class SyncFolderAdaptiveSyncTest {
    @Test
    fun `nested provider notification accelerates scan and observer is removed offline`() =
        runTest {
            val rig = Rig(this)
            try {
                runCurrent()
                advanceTimeBy(130_001)
                rig.provider.write("nested/new.txt", "new")
                advanceTimeBy(2_001)
                assertEquals(
                    listOf("nested/new.txt"),
                    rig.sent
                        .single()
                        .entries
                        .map { it.relativePath },
                )
                rig.transport.value = null
                runCurrent()
                val listings = rig.provider.listings
                rig.provider.write("nested/offline.txt", "offline")
                advanceTimeBy(600_000)
                assertEquals(listings, rig.provider.listings)
                assertFalse(rig.manager.status.value.syncing)
            } finally {
                rig.close()
            }
        }

    @Test
    fun `silent provider still detects changes at periodic deadline`() =
        runTest {
            val rig = Rig(this)
            try {
                rig.provider.notifying = false
                advanceTimeBy(130_001)
                rig.provider.write("silent.txt", "changed")
                advanceTimeBy(59_999)
                runCurrent()
                assertEquals(
                    listOf("silent.txt"),
                    rig.sent
                        .single()
                        .entries
                        .map { it.relativePath },
                )
            } finally {
                rig.close()
            }
        }

    @Test
    fun `reconnect and change of bulk kind scan immediately`() =
        runTest {
            val rig = Rig(this)
            try {
                advanceTimeBy(130_001)
                rig.transport.value = null
                runCurrent()
                rig.provider.write("offline.txt", "offline")
                rig.transport.value = TransportKind.LAN
                runCurrent()
                assertEquals(1, rig.sent.size)
                val beforeSwitch = rig.provider.listings
                rig.transport.value = TransportKind.CLOUD
                runCurrent()
                assertTrue(rig.provider.listings > beforeSwitch)
            } finally {
                rig.close()
            }
        }

    @Test
    fun `failed durable package survives disconnect and then discovers newer offline files`() =
        runTest {
            val attempts = mutableListOf<String>()
            val rig =
                Rig(this) { id ->
                    attempts += id
                    if (attempts.size == 1) throw IOException("temporary transfer failure")
                }
            try {
                rig.provider.write("first.txt", "first")
                runCurrent()
                assertEquals(1, attempts.size)
                assertNotNull(rig.manager.status.value.error)
                rig.transport.value = null
                runCurrent()
                assertEquals(
                    1,
                    rig.outgoing
                        .listFiles()
                        .orEmpty()
                        .size,
                )
                rig.provider.write("second.txt", "second")
                rig.transport.value = TransportKind.LAN
                runCurrent()
                assertEquals(attempts.first(), attempts[1])
                advanceTimeBy(2_001)
                assertEquals(listOf("first.txt", "second.txt"), rig.sent.flatMap { it.entries }.map { it.relativePath })
                assertEquals(
                    0,
                    rig.outgoing
                        .listFiles()
                        .orEmpty()
                        .size,
                )
            } finally {
                rig.close()
            }
        }

    @Test
    fun `more than one hundred changes drain as fast batches`() =
        runTest {
            val rig = Rig(this)
            try {
                repeat(205) { rig.provider.write("file-$it.txt", "$it") }
                runCurrent()
                advanceTimeBy(4_001)
                assertEquals(listOf(100, 100, 5), rig.sent.map { it.entries.size })
                assertEquals(
                    205,
                    rig.sent
                        .flatMap { it.entries }
                        .map { it.relativePath }
                        .distinct()
                        .size,
                )
            } finally {
                rig.close()
            }
        }

    @Test
    fun `local deletion still sends tombstone`() =
        runTest {
            val rig = Rig(this)
            try {
                rig.provider.write("deleted.txt", "old")
                runCurrent()
                rig.provider.remove("deleted.txt")
                advanceTimeBy(2_001)
                val entry =
                    rig.sent
                        .last()
                        .entries
                        .single()
                assertTrue(entry.deleted)
                assertEquals(
                    rig.sent
                        .first()
                        .entries
                        .single()
                        .sha256,
                    entry.baseSha256,
                )
            } finally {
                rig.close()
            }
        }

    @Test
    fun `peer conflict queues the canonical winner and the preserved losing payload`() =
        runTest {
            val rig = Rig(this)
            try {
                rig.provider.write("report.txt", "original")
                runCurrent()
                val original =
                    rig.sent
                        .single()
                        .entries
                        .single()
                rig.provider.write("report.txt", "local edit", 2000)
                val entry =
                    original.copy(
                        sha256 = sha256Hex("peer edit".byteInputStream()),
                        sizeBytes = 9,
                        versionId = "peer-version",
                        baseSha256 = original.sha256,
                    )
                assertTrue(rig.manager.applyPackage(rig.packageFile(entry, "peer edit"), "Mac"))
                advanceTimeBy(2_001)
                assertEquals(
                    "local edit",
                    rig.provider.directory
                        .resolve("report.txt")
                        .readText(),
                )
                val copy =
                    rig.provider.directory
                        .listFiles()!!
                        .single { "конфликт" in it.name }
                assertEquals("peer edit", copy.readText())
                assertEquals(
                    setOf("report.txt", copy.name),
                    rig.sent
                        .last()
                        .entries
                        .map { it.relativePath }
                        .toSet(),
                )
            } finally {
                rig.close()
            }
        }

    @Test
    fun `peer deletion moves file to trash without echo or exporting trash`() =
        runTest {
            val rig = Rig(this)
            try {
                rig.provider.write("remove.txt", "original")
                runCurrent()
                val original =
                    rig.sent
                        .single()
                        .entries
                        .single()
                val deletion =
                    original.copy(
                        sha256 = null,
                        sizeBytes = 0,
                        modifiedAt = System.currentTimeMillis(),
                        deleted = true,
                        baseSha256 = original.sha256,
                        versionId = "peer-deletion",
                    )
                assertTrue(rig.manager.applyPackage(rig.packageFile(deletion), "Mac"))
                advanceTimeBy(20_001)
                assertFalse(
                    rig.provider.directory
                        .resolve("remove.txt")
                        .exists(),
                )
                val trash =
                    rig.provider.directory
                        .resolve(".Skein Link Trash")
                        .walkTopDown()
                        .single { it.isFile }
                assertEquals("original", trash.readText())
                assertEquals(1, rig.sent.size)
            } finally {
                rig.close()
            }
        }

    @Test
    fun `unknown modified time never hides a same size edit`() =
        runTest {
            val rig = Rig(this)
            try {
                rig.provider.unknownModifiedTime = true
                rig.provider.notifying = false
                rig.provider.write("same.txt", "first")
                runCurrent()
                rig.provider.write("same.txt", "other")
                advanceTimeBy(2_001)
                assertEquals(2, rig.sent.size)
                assertFalse(
                    rig.sent
                        .first()
                        .entries
                        .single()
                        .sha256 ==
                        rig.sent
                            .last()
                            .entries
                            .single()
                            .sha256,
                )
            } finally {
                rig.close()
            }
        }

    @Test
    fun `null cursor cannot be mistaken for an empty folder`() {
        val provider =
            SyncFolderProviderFixture().apply {
                install()
                nullListing = true
            }
        assertThrows(IllegalArgumentException::class.java) { SyncFolderDocuments(provider.app, provider.tree).scan() }
    }

    @Test
    fun `failed listing retains baseline and cannot emit deletions`() =
        runTest {
            val rig = Rig(this)
            try {
                rig.provider.write("keep.txt", "original")
                runCurrent()
                rig.provider.nullListing = true
                advanceTimeBy(2_001)
                assertEquals(1, rig.sent.size)
                assertNotNull(rig.manager.status.value.error)
                rig.provider.nullListing = false
                advanceTimeBy(10_001)
                assertEquals(1, rig.sent.size)
            } finally {
                rig.close()
            }
        }

    private class Rig(
        private val scope: TestScope,
        beforeUpload: (String) -> Unit = {},
    ) {
        val provider = SyncFolderProviderFixture().apply { install() }
        val transport = MutableStateFlow<TransportKind?>(TransportKind.LAN)
        val sent = mutableListOf<Message.SyncFolderBatch>()
        val outgoing = provider.app.filesDir.resolve("sync-folder/outgoing")
        val manager =
            SyncFolderManager(provider.app, { _, file, id ->
                beforeUpload(id)
                ZipFile(file).use { archive ->
                    sent +=
                        MessageCodec.decode(
                            archive.getInputStream(archive.getEntry("manifest.cbor")).use {
                                it.readBytes()
                            },
                        ) as Message.SyncFolderBatch
                }
            }, StandardTestDispatcher(scope.testScheduler))
        private val worker: Job

        init {
            SyncFolderSettingsStore.getInstance(provider.app).selectDirectory(provider.tree)
            worker =
                scope.backgroundScope.launch {
                    manager.run(
                        DeviceInfo("mac", "Mac", DeviceType.MAC, "localhost", 1, "pin", 1, 1, false),
                        "phone",
                        transport,
                    )
                }
        }

        fun packageFile(
            entry: Message.SyncFolderEntry,
            payload: String? = null,
        ): File =
            provider.app.cacheDir.resolve("incoming.skeinsync").apply {
                ZipOutputStream(outputStream()).use { zip ->
                    zip.putNextEntry(ZipEntry("manifest.cbor"))
                    zip.write(
                        MessageCodec.encode(
                            Message.SyncFolderBatch("peer-batch", "peer", System.currentTimeMillis(), listOf(entry)),
                        ),
                    )
                    zip.closeEntry()
                    if (payload != null) {
                        zip.putNextEntry(ZipEntry("payload/0"))
                        zip.write(payload.toByteArray())
                        zip.closeEntry()
                    }
                }
            }

        fun close() {
            worker.cancel()
            scope.runCurrent()
        }
    }
}
