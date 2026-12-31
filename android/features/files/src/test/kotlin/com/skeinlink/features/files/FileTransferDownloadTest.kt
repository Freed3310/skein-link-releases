package com.skeinlink.features.files

import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.ProtocolException
import java.net.URL
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class FileTransferDownloadTest {
    private val device = DeviceInfo("mac", "Mac", DeviceType.MAC, "localhost", 1234, "pin", 1, 1, false)
    private val bytes = ByteArray(204800) { (it % 251).toByte() }

    @Test
    fun `truncated fixed length body retries and reconstructs the original file`() =
        runTest {
            assertInterruptedDownloadRecovers(protocolException = true)
        }

    @Test
    fun `early plain EOF resumes from the verified partial checkpoint`() =
        runTest {
            assertInterruptedDownloadRecovers(protocolException = false)
        }

    @Test
    fun `an oversized body is rejected without retrying`() =
        runTest {
            val attempts = AtomicInteger()
            val client =
                FileTransferClient(device) { _, _ ->
                    attempts.incrementAndGet()
                    FakeDownload(bytes + byteArrayOf(1), false, false, declaredSize = bytes.size)
                }
            val error =
                runCatching {
                    retryInterruptedTransfer("oversized body") {
                        client.download("token", 1234, bytes.size.toLong(), ByteArrayOutputStream(), onProgress = {})
                    }
                }.exceptionOrNull()
            assertEquals(1, attempts.get())
            assertEquals(FileTransferFailure.SERVER, classifyFileTransferFailure(requireNotNull(error)))
        }

    private suspend fun assertInterruptedDownloadRecovers(protocolException: Boolean) {
        val attempts = AtomicInteger()
        val output = ByteArrayOutputStream()
        var checkpoint = 0L
        var prefix = EMPTY_SHA256
        val digest = bytes.inputStream().use(::sha256Hex)
        val requests = mutableListOf<FakeDownload>()
        val client =
            FileTransferClient(device) { _, _ ->
                FakeDownload(bytes, attempts.incrementAndGet() == 1, protocolException).also(requests::add)
            }
        val receivedDigest =
            retryInterruptedTransfer("test download") {
                val retained = output.toByteArray().copyOf(checkpoint.toInt())
                output.reset()
                output.write(retained)
                client.download(
                    token = "test-token",
                    serverPort = 1234,
                    expectedSize = bytes.size.toLong(),
                    output = output,
                    resumeOffset = checkpoint,
                    resumePrefixSha256 = prefix,
                    openExisting = { output.toByteArray().inputStream() },
                    onCheckpoint = { offset, hash ->
                        checkpoint = offset
                        prefix = hash
                    },
                    onProgress = {},
                )
            }
        assertEquals(2, attempts.get())
        assertArrayEquals(bytes, output.toByteArray())
        assertEquals(digest, receivedDigest)
        assertEquals(digest, prefix)
        assertEquals(bytes.size.toLong(), checkpoint)
        assertTrue(requests.all { it.disconnected })
        assertEquals("bytes=4096-", requests.last().getRequestProperty("Range"))
    }

    private class FakeDownload(
        private val bytes: ByteArray,
        private val interrupted: Boolean,
        private val protocolException: Boolean,
        private val declaredSize: Int = bytes.size,
    ) : HttpURLConnection(URL("https://localhost/test")) {
        var disconnected = false
        private val offset: Int
            get() = getRequestProperty("Range")?.removePrefix("bytes=")?.removeSuffix("-")?.toInt() ?: 0

        override fun connect() = Unit

        override fun disconnect() {
            disconnected = true
        }

        override fun usingProxy() = false

        override fun getResponseCode(): Int = if (offset == 0) HTTP_OK else HTTP_PARTIAL

        override fun getContentLengthLong(): Long = (declaredSize - offset).toLong()

        override fun getHeaderField(name: String): String? =
            when (name) {
                "X-Skein-SHA256" -> bytes.inputStream().use(::sha256Hex)
                "X-Skein-Prefix-SHA256" -> bytes.copyOf(offset).inputStream().use(::sha256Hex)
                "Content-Range" -> "bytes $offset-${bytes.lastIndex}/${bytes.size}"
                else -> null
            }

        override fun getInputStream(): InputStream {
            if (!interrupted) return bytes.copyOfRange(offset, bytes.size).inputStream()
            return object : InputStream() {
                private val partial = bytes.copyOf(4096).inputStream()

                override fun read(): Int {
                    val byte = partial.read()
                    if (byte == -1 && protocolException) throw ProtocolException("unexpected end of stream")
                    return byte
                }

                override fun read(
                    buffer: ByteArray,
                    off: Int,
                    len: Int,
                ): Int {
                    val count = partial.read(buffer, off, len)
                    if (count == -1 && protocolException) throw ProtocolException("unexpected end of stream")
                    return count
                }
            }
        }
    }
}
