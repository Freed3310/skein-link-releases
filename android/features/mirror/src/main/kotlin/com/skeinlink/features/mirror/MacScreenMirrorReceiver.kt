package com.skeinlink.features.mirror

import android.content.Context
import android.media.MediaCodec
import android.media.MediaFormat
import android.os.SystemClock
import android.util.Log
import com.skeinlink.core.mirror.MirrorFeedbackWindow
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.ActiveTransportHolder
import com.skeinlink.core.transport.DeliveryPolicy
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.DataInputStream
import javax.net.ssl.SSLSocket

private const val MAX_ACCESS_UNIT_SIZE = 8 * 1_024 * 1_024

internal class MacScreenMirrorReceiver(
    private val context: Context,
) {
    private var socket: SSLSocket? = null
    private val decoder = ScreenMirrorPreviewDecoder(MacScreenMirrorController::currentPreviewSurface)
    private val feedbackWindow = MirrorFeedbackWindow("mac_to_android")
    private val feedbackQueue = Channel<Message.MirrorFeedback>(Channel.CONFLATED)
    private val feedbackScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    init {
        feedbackScope.launch {
            for (feedback in feedbackQueue) {
                try {
                    ActiveTransportHolder.current.value?.send(MessageCodec.encode(feedback), DeliveryPolicy.LIVE_EVENT)
                } catch (error: CancellationException) {
                    throw error
                } catch (
                    @Suppress("TooGenericExceptionCaught") error: Exception,
                ) {
                    Log.w("MacMirrorReceiver", "Could not send live mirror feedback", error)
                }
            }
        }
    }

    suspend fun run(
        host: String,
        fingerprint: String,
        onStreaming: (Int, Int) -> Unit,
    ) = withContext(Dispatchers.IO) {
        val connection = connectMirrorSocket(context, host, fingerprint)
        socket = connection
        writeMirrorViewerHello(connection.outputStream)

        val input = DataInputStream(connection.inputStream)
        check(input.readInt() == MIRROR_STREAM_MAGIC) { "Mac sent an invalid mirror header" }
        check(input.readInt() == MIRROR_STREAM_VERSION) { "Unsupported Mac mirror stream version" }
        val width = input.readInt()
        val height = input.readInt()
        input.readInt()
        check(width in 1..8_192 && height in 1..8_192) { "Mac sent invalid mirror dimensions" }
        decoder.updateFormat(MediaFormat.createVideoFormat("video/avc", width, height))
        onStreaming(width, height)

        while (true) {
            coroutineContext.ensureActive()
            val size = input.readInt()
            val presentationTimeUs = input.readLong()
            val flags = input.readInt()
            check(size in 1..MAX_ACCESS_UNIT_SIZE) { "Mac sent an invalid H.264 access unit" }
            val accessUnit = ByteArray(size)
            input.readFully(accessUnit)
            decoder.consume(accessUnit, presentationTimeUs, flags and MediaCodec.BUFFER_FLAG_KEY_FRAME)
            feedbackWindow
                .receive(
                    decoder.feedbackPresentationTimeUs(presentationTimeUs),
                    decoder.droppedFrames(),
                    SystemClock.elapsedRealtime(),
                )?.let { feedbackQueue.trySend(it) }
        }
    }

    fun release() {
        runCatching { socket?.close() }
        socket = null
        decoder.release()
        feedbackQueue.close()
        feedbackScope.cancel()
    }
}
