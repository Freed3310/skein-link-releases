package com.skeinlink.features.files

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.file.Files

class FileTransferManagerTest {
    @Test
    fun `resume response accepts only a valid content range start`() {
        assertEquals(1_048_576L, parseContentRangeStart("bytes 1048576-2097151/4194304"))
        assertNull(parseContentRangeStart("items 1-2/3"))
        assertNull(parseContentRangeStart("bytes invalid-2/3"))
    }

    @Test
    fun `prefix digest covers only the acknowledged bytes`() {
        val digest = sha256Hex("Skein Link resume".byteInputStream(), byteCount = 5)

        assertEquals("9b1dd2c28033f34616882fa6ab31937f1de6d570cbbb680c5657e646f461ec89", digest)
    }

    @Test
    fun `only connection failures are retried`() {
        assertTrue(isRetryableTransferFailure(java.net.ConnectException("offline")))
        assertTrue(isRetryableTransferFailure(java.io.EOFException("interrupted")))
        assertFalse(isRetryableTransferFailure(FileTransferException("HTTP 409")))
    }

    @Test
    fun `browser preview suppresses progress and completion notifications`() {
        assertFalse(shouldNotifyBrowserUpload(request(previewOnly = true)))
        assertTrue(shouldNotifyBrowserUpload(request()))
    }

    @Test
    fun `Explorer suppresses notifications independently of silent flag`() {
        assertFalse(shouldNotifyBrowserUpload(request().copy(requestId = "explorer-123")))
    }

    @Test
    fun `only Explorer reads writes and previews stay out of browser history`() {
        assertFalse(recordBrowserTransfer("explorer-123"))
        assertFalse(request(silent = true).copy(requestId = "explorer-123").recordsHistory())
        assertFalse(request(previewOnly = true).recordsHistory())
        assertTrue(recordBrowserTransfer("manual"))
        assertTrue(request().recordsHistory())
        assertTrue(request(silent = true).recordsHistory())
    }

    @Test
    fun `background media import suppresses progress and completion notifications`() {
        assertFalse(shouldNotifyBrowserUpload(request(silent = true)))
    }

    @Test
    fun `atomic publication keeps final name absent until commit`() {
        val directory = Files.createTempDirectory("skein-link-publish").toFile()
        try {
            val staging = directory.resolve(".transfer.skeinpart")
            val target = directory.resolve("received.txt")
            staging.writeText("verified payload")

            assertFalse(target.exists())
            commitAtomicSibling(staging, target)

            assertFalse(staging.exists())
            assertEquals("verified payload", target.readText())
        } finally {
            directory.deleteRecursively()
        }
    }

    private fun request(
        previewOnly: Boolean = false,
        silent: Boolean = false,
    ) = Message.StorageDownloadRequest(
        requestId = "request-1",
        transferId = "transfer-1",
        entryId = "file-1",
        previewOnly = previewOnly,
        silent = silent,
    )
}
