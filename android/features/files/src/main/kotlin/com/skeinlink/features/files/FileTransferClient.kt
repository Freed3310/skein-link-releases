package com.skeinlink.features.files

import android.os.SystemClock
import android.util.Log
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.PinnedTrustManager
import com.skeinlink.core.pairing.hexFingerprintToBytes
import com.skeinlink.core.transport.DataPlaneEndpoints
import com.skeinlink.identity.AndroidClientIdentity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.EOFException
import java.io.InputStream
import java.io.OutputStream
import java.net.ConnectException
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLContext

private const val TAG = "FileTransfer"
private const val FILE_SERVICE_FALLBACK_PORT = 57_997
private const val CONNECT_TIMEOUT_MS = 7_000
private const val READ_TIMEOUT_MS = 60_000
private const val FOLDER_UPLOAD_RESPONSE_TIMEOUT_MS = 10 * 60_000

private const val BUFFER_SIZE = 1024 * 1024
internal const val CHECKPOINT_INTERVAL_BYTES = 4L * 1024 * 1024
internal const val PROGRESS_UPDATE_INTERVAL_MS = 100L
internal const val EMPTY_SHA256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"

internal class FileTransferClient(
    private val device: DeviceInfo,
    private val connectionFactory: ((Pair<String, Int>, String) -> HttpURLConnection)? = null,
) {
    private fun requireUploadOffset(
        offset: Long,
        size: Long,
    ) {
        if (offset !in 0..size) throw FileTransferException("Mac returned an invalid resume offset")
    }

    suspend fun upload(
        metadata: FileMetadata,
        transferId: String,
        openInput: () -> InputStream,
        control: FileTransferControl? = null,
        browserRequestId: String? = null,
        browserFolderArchive: Boolean = false,
        onProgress: (Float) -> Unit,
    ) = withContext(Dispatchers.IO) {
        val endpoint = resolveFileEndpoint(device.host, FILE_SERVICE_FALLBACK_PORT)
        control?.awaitReady()
        val digest = openInput().use(::sha256Hex)
        control?.awaitReady()
        val checkpoint = queryUploadCheckpoint(endpoint, metadata, transferId, digest, control)
        val acceptedOffset = checkpoint.offset
        requireUploadOffset(acceptedOffset, metadata.sizeBytes)
        val localPrefixDigest = openInput().use { sha256Hex(it, acceptedOffset) }
        if (!checkpoint.prefixSha256.equals(localPrefixDigest, ignoreCase = true)) {
            throw FileTransferException("Mac resume checkpoint failed integrity verification")
        }
        if (checkpoint.completed) {
            check(acceptedOffset == metadata.sizeBytes) { "Mac returned an invalid completion checkpoint" }
            onProgress(1f)
            return@withContext
        }
        val connection = openConnection(endpoint, "/v1/files/$transferId")
        control?.attach(connection)
        try {
            if (browserFolderArchive || metadata.mimeType == SYNC_FOLDER_PACKAGE_MIME) {
                connection.readTimeout = FOLDER_UPLOAD_RESPONSE_TIMEOUT_MS
            }
            connection.requestMethod = "POST"
            connection.doOutput = true
            connection.setFixedLengthStreamingMode(metadata.sizeBytes - acceptedOffset)
            connection.setRequestProperty("Content-Type", metadata.mimeType)
            connection.setRequestProperty(
                "X-Skein-Filename",
                Base64.getUrlEncoder().withoutPadding().encodeToString(metadata.displayName.toByteArray()),
            )
            connection.setRequestProperty("X-Skein-Transfer-Id", transferId)
            connection.setRequestProperty("X-Skein-Offset", acceptedOffset.toString())
            connection.setRequestProperty("X-Skein-Total-Length", metadata.sizeBytes.toString())
            connection.setRequestProperty("X-Skein-SHA256", digest)
            if (browserRequestId != null) {
                connection.setRequestProperty("X-Skein-Browser-Request-Id", browserRequestId)
            }
            if (browserFolderArchive) {
                connection.setRequestProperty("X-Skein-Browser-Folder", "1")
            }
            val startedAt = SystemClock.elapsedRealtime()
            openInput().use { input ->
                seekUploadStart(input, acceptedOffset, control)
                connection.outputStream.use { output ->
                    copyWithProgress(input, output, metadata.sizeBytes, acceptedOffset, onProgress, control)
                }
            }
            val responseCode = connection.responseCode
            logThroughput(metadata.sizeBytes - acceptedOffset, SystemClock.elapsedRealtime() - startedAt)
            if (responseCode != HttpURLConnection.HTTP_CREATED) {
                throw FileTransferException("Mac rejected the upload (HTTP $responseCode)")
            }
            onProgress(1f)
        } finally {
            control?.detach(connection)
            connection.disconnect()
        }
    }

    private suspend fun seekUploadStart(
        input: InputStream,
        offset: Long,
        control: FileTransferControl?,
    ) {
        skipFully(input, offset)
        control?.awaitReady()
    }

    suspend fun download(
        token: String,
        serverPort: Int,
        expectedSize: Long,
        output: OutputStream,
        resumeOffset: Long = 0L,
        resumePrefixSha256: String = EMPTY_SHA256,
        openExisting: (() -> InputStream)? = null,
        control: FileTransferControl? = null,
        onExpectedDigest: (String) -> Unit = {},
        onCheckpoint: (Long, String) -> Unit = { _, _ -> },
        onProgress: (Float) -> Unit,
    ) = withContext(Dispatchers.IO) {
        val endpoint = resolveFileEndpoint(device.host, serverPort)
        val connection = openConnection(endpoint, "/v1/files/$token")
        control?.attach(connection)
        try {
            connection.requestMethod = "GET"
            if (resumeOffset > 0L) connection.setRequestProperty("Range", "bytes=$resumeOffset-")
            val expectedDigest =
                validateDownloadResponse(connection, expectedSize, resumeOffset, resumePrefixSha256)
            onExpectedDigest(expectedDigest)
            val receivedDigest = MessageDigest.getInstance("SHA-256")
            if (resumeOffset > 0L) {
                val existingInput = requireNotNull(openExisting) { "Resume source is not available" }
                existingInput().use { updateDigest(receivedDigest, it, resumeOffset) }
                check(digestHex(receivedDigest) == resumePrefixSha256) {
                    "Local resume checkpoint failed integrity verification"
                }
            }
            val startedAt = SystemClock.elapsedRealtime()
            val totalCopied =
                connection.inputStream.use { input ->
                    copyWithProgress(
                        input,
                        output,
                        expectedSize,
                        resumeOffset,
                        onProgress,
                        control,
                        receivedDigest,
                        onCheckpoint,
                    )
                }
            logThroughput(totalCopied - resumeOffset, SystemClock.elapsedRealtime() - startedAt)
            if (totalCopied < expectedSize) {
                throw EOFException("Download ended early ($totalCopied of $expectedSize bytes)")
            }
            if (totalCopied > expectedSize) {
                throw FileTransferException("Downloaded file exceeds its expected size")
            }
            onProgress(1f)
            expectedDigest.lowercase()
        } finally {
            control?.detach(connection)
            connection.disconnect()
        }
    }

    private fun openConnection(
        endpoint: Pair<String, Int>,
        path: String,
    ): HttpURLConnection {
        connectionFactory?.let { return it(endpoint, path) }
        val host = endpoint.first.let { if (':' in it && !it.startsWith("[")) "[$it]" else it }
        Log.i(TAG, "Opening $host:${endpoint.second}$path")
        val connection = URL("https://$host:${endpoint.second}$path").openConnection() as HttpsURLConnection
        val trustManager = PinnedTrustManager(device.tlsFingerprint.hexFingerprintToBytes())
        val sslContext =
            SSLContext.getInstance("TLS").apply {
                init(AndroidClientIdentity.keyManagers(), arrayOf(trustManager), SecureRandom())
            }
        connection.sslSocketFactory = sslContext.socketFactory
        connection.hostnameVerifier = javax.net.ssl.HostnameVerifier { _, _ -> true }
        connection.connectTimeout = CONNECT_TIMEOUT_MS
        connection.readTimeout = READ_TIMEOUT_MS
        connection.useCaches = false
        return connection
    }

    private suspend fun copyWithProgress(
        input: InputStream,
        output: OutputStream,
        total: Long,
        initialCopied: Long,
        onProgress: (Float) -> Unit,
        control: FileTransferControl? = null,
        digest: MessageDigest? = null,
        onCheckpoint: (Long, String) -> Unit = { _, _ -> },
    ): Long {
        val buffer = ByteArray(BUFFER_SIZE)
        var copied = initialCopied
        var lastProgressAt = 0L
        var lastReportedProgress = 0f
        var lastCheckpoint = initialCopied
        try {
            while (true) {
                control?.awaitReady()
                val count =
                    readTransferChunk(input, buffer, copied > lastCheckpoint, digest) { partial ->
                        output.flush()
                        onCheckpoint(copied, digestHex(partial))
                    }
                if (count < 0) break
                output.write(buffer, 0, count)
                digest?.update(buffer, 0, count)
                copied += count
                if (shouldWriteCheckpoint(digest, copied, total, lastCheckpoint)) {
                    output.flush()
                    onCheckpoint(copied, digestHex(requireNotNull(digest)))
                    lastCheckpoint = copied
                }
                val reported = reportTransferProgress(copied, total, lastProgressAt, onProgress)
                if (reported != null) {
                    lastProgressAt = reported.first
                    lastReportedProgress = reported.second
                }
            }
        } catch (error: CancellationException) {
            flushInterruptedCheckpoint(output, digest, copied, lastCheckpoint, onCheckpoint)
            throw error
        }
        output.flush()
        if (digest != null && lastCheckpoint != copied) onCheckpoint(copied, digestHex(digest))
        if (total > 0L && lastReportedProgress < 1f) onProgress(1f)
        return copied
    }

    private fun queryUploadCheckpoint(
        endpoint: Pair<String, Int>,
        metadata: FileMetadata,
        transferId: String,
        digest: String,
        control: FileTransferControl?,
    ): UploadCheckpoint {
        val connection = openConnection(endpoint, "/v1/files/$transferId")
        control?.attach(connection)
        return try {
            connection.requestMethod = "HEAD"
            connection.setRequestProperty(
                "X-Skein-Filename",
                Base64.getUrlEncoder().withoutPadding().encodeToString(metadata.displayName.toByteArray()),
            )
            connection.setRequestProperty("X-Skein-Total-Length", metadata.sizeBytes.toString())
            connection.setRequestProperty("X-Skein-SHA256", digest)
            val responseCode = connection.responseCode
            if (responseCode != HttpURLConnection.HTTP_OK) {
                failTransfer("Mac rejected the resume query (HTTP $responseCode)")
            }
            val offset =
                connection.getHeaderField("X-Skein-Offset")?.toLongOrNull()
                    ?: failTransfer("Mac omitted the resume offset")
            val prefixSha256 =
                connection
                    .getHeaderField("X-Skein-Prefix-SHA256")
                    ?.takeIf { it.matches(Regex("[0-9a-fA-F]{64}")) }
                    ?: failTransfer("Mac omitted the resume checkpoint hash")
            UploadCheckpoint(offset, prefixSha256, connection.getHeaderField("X-Skein-Completed") == "true")
        } finally {
            control?.detach(connection)
            connection.disconnect()
        }
    }
}

private fun validateDownloadResponse(
    connection: HttpURLConnection,
    expectedSize: Long,
    resumeOffset: Long,
    localPrefixSha256: String,
): String {
    val responseCode = connection.responseCode
    val expectedCode = if (resumeOffset > 0L) HttpURLConnection.HTTP_PARTIAL else HttpURLConnection.HTTP_OK
    if (responseCode != expectedCode) failTransfer("Mac could not provide the file (HTTP $responseCode)")
    val responseLength = connection.contentLengthLong
    if (responseLength >= 0L && responseLength != expectedSize - resumeOffset) {
        failTransfer("File size changed before download")
    }
    if (resumeOffset > 0L && parseContentRangeStart(connection.getHeaderField("Content-Range")) != resumeOffset) {
        failTransfer("Mac returned an invalid resume range")
    }
    val expectedDigest =
        connection
            .getHeaderField("X-Skein-SHA256")
            ?.takeIf(::isSHA256)
            ?: failTransfer("Mac omitted the file integrity hash")
    val peerPrefixDigest =
        connection
            .getHeaderField("X-Skein-Prefix-SHA256")
            ?.takeIf(::isSHA256)
            ?: failTransfer("Mac omitted the resume checkpoint hash")
    if (!peerPrefixDigest.equals(localPrefixSha256, ignoreCase = true)) {
        failTransfer("Mac resume checkpoint failed integrity verification")
    }
    return expectedDigest.lowercase()
}

private fun isSHA256(value: String): Boolean = value.matches(Regex("[0-9a-fA-F]{64}"))

internal fun digestHex(digest: MessageDigest): String =
    (digest.clone() as MessageDigest).digest().joinToString("") { "%02x".format(it) }

private fun updateDigest(
    digest: MessageDigest,
    input: InputStream,
    byteCount: Long,
) {
    var remaining = byteCount
    val buffer = ByteArray(BUFFER_SIZE)
    while (remaining > 0L) {
        val count = input.read(buffer, 0, minOf(remaining, buffer.size.toLong()).toInt())
        if (count < 0) failTransfer("Local resume source changed")
        digest.update(buffer, 0, count)
        remaining -= count
    }
}

private fun failTransfer(message: String): Nothing = throw FileTransferException(message)

private data class UploadCheckpoint(
    val offset: Long,
    val prefixSha256: String,
    val completed: Boolean,
)

private fun resolveFileEndpoint(
    host: String,
    port: Int,
): Pair<String, Int> =
    try {
        DataPlaneEndpoints.resolve(host, port)
    } catch (error: IllegalStateException) {
        throw ConnectException("File data channel is not ready").also { it.initCause(error) }
    }

internal fun parseContentRangeStart(value: String?): Long? {
    if (value == null || !value.startsWith("bytes ")) return null
    return value.removePrefix("bytes ").substringBefore('-').toLongOrNull()
}

internal fun sha256Hex(
    input: InputStream,
    byteCount: Long? = null,
): String {
    require(byteCount == null || byteCount >= 0L)
    val digest = MessageDigest.getInstance("SHA-256")
    val buffer = ByteArray(BUFFER_SIZE)
    var remaining = byteCount
    while (remaining == null || remaining > 0L) {
        val requested = remaining?.let { minOf(it, buffer.size.toLong()).toInt() } ?: buffer.size
        val count = input.read(buffer, 0, requested)
        if (count < 0) break
        digest.update(buffer, 0, count)
        if (remaining != null) remaining -= count
    }
    if (remaining != null && remaining != 0L) throw FileTransferException("Source file changed before resume")
    return digest.digest().joinToString("") { "%02x".format(it) }
}

private fun skipFully(
    input: InputStream,
    count: Long,
) {
    var remaining = count
    val scratch = ByteArray(64 * 1024)
    while (remaining > 0L) {
        val skipped = input.skip(remaining)
        if (skipped > 0L) {
            remaining -= skipped
            continue
        }
        val read = input.read(scratch, 0, minOf(remaining, scratch.size.toLong()).toInt())
        if (read < 0) throw FileTransferException("Source file changed before resume")
        remaining -= read
    }
}

private fun logThroughput(
    bytes: Long,
    elapsedMillis: Long,
) {
    if (bytes <= 0L || elapsedMillis <= 0L) return
    val megabytes = bytes.toDouble() / (1024 * 1024)
    val seconds = elapsedMillis.toDouble() / 1000
    Log.i(TAG, "Transferred %.1f MB in %.1f s (%.1f MB/s)".format(megabytes, seconds, megabytes / seconds))
}

class FileTransferException(
    message: String,
) : Exception(message)
