package com.skeinlink.features.mirror

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaFormat
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.util.Log
import android.view.Surface
import android.view.WindowManager
import com.skeinlink.core.mirror.AdaptiveMirrorQuality
import com.skeinlink.core.transport.ActiveTransportHolder
import com.skeinlink.core.transport.TransportKind
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import javax.net.ssl.SSLSocket

private const val TAG = "ScreenMirrorCapture"
private const val VIDEO_MIME_TYPE = "video/avc"
private const val VIDEO_I_FRAME_INTERVAL_SECONDS = 1
private const val CODEC_DEQUEUE_TIMEOUT_US = 10_000L

internal data class MirrorEncodingProfile(
    val maximumLongEdge: Int,
    val frameRate: Int,
    val bitRate: Int,
)

internal fun mirrorEncodingProfile(transportKind: TransportKind?): MirrorEncodingProfile =
    if (transportKind != TransportKind.LAN && transportKind != TransportKind.USB) {
        MirrorEncodingProfile(maximumLongEdge = 1_280, frameRate = 20, bitRate = 700_000)
    } else {
        MirrorEncodingProfile(maximumLongEdge = 1_280, frameRate = 30, bitRate = 6_000_000)
    }

internal class ScreenMirrorCapture(
    private val context: Context,
) {
    private var mediaProjection: MediaProjection? = null
    private var virtualDisplay: VirtualDisplay? = null
    private var codec: MediaCodec? = null
    private var inputSurface: Surface? = null
    private var streamSocket: SSLSocket? = null
    private val previewDecoder = ScreenMirrorPreviewDecoder(ScreenMirrorController::currentPreviewSurface)
    private val resourcesLock = Any()
    private var quality: AdaptiveMirrorQuality? = null
    private var appliedBitRate = 0

    suspend fun run(
        resultCode: Int,
        resultData: Intent,
        host: String,
        fingerprint: String,
        onProjectionStopped: () -> Unit,
        onStreaming: () -> Unit,
    ) {
        check(resultCode == Activity.RESULT_OK) { "Screen capture permission was not granted" }
        check(host.isNotBlank() && fingerprint.isNotBlank()) { "Paired Mac endpoint is unavailable" }
        val transportKind = ActiveTransportHolder.current.value?.kind
        val profile = mirrorEncodingProfile(transportKind)
        quality =
            AdaptiveMirrorQuality(
                "android_to_mac",
                profile.bitRate,
                if (transportKind == TransportKind.LAN || transportKind == TransportKind.USB) 6_000_000 else 2_500_000,
            ).also { ScreenMirrorController.qualityController = it }
        appliedBitRate = profile.bitRate
        val geometry = captureGeometry(profile.maximumLongEdge)
        Log.i(
            TAG,
            "Mirror encoding profile: ${geometry.width}x${geometry.height}, " +
                "${profile.frameRate} fps, ${profile.bitRate} bps",
        )
        val socket = connectMirrorSocket(context, host, fingerprint)
        streamSocket = socket
        val writer = MirrorStreamWriter(socket.outputStream)
        writer.writeHeader(geometry.width, geometry.height, geometry.rotationDegrees)

        val projection = createProjection(resultCode, resultData, onProjectionStopped)
        mediaProjection = projection
        val encoder = createEncoder(geometry.width, geometry.height, profile)
        codec = encoder
        val surface = encoder.createInputSurface()
        inputSurface = surface
        encoder.start()
        virtualDisplay = createVirtualDisplay(projection, encoder, surface, geometry)
        onStreaming()
        drainEncoder(encoder, writer)
    }

    fun release() {
        synchronized(resourcesLock) {
            runCatching { virtualDisplay?.release() }
            virtualDisplay = null
            runCatching { inputSurface?.release() }
            inputSurface = null
            runCatching { codec?.stop() }
            runCatching { codec?.release() }
            codec = null
            runCatching { mediaProjection?.stop() }
            mediaProjection = null
            runCatching { streamSocket?.close() }
            streamSocket = null
            previewDecoder.release()
            if (ScreenMirrorController.qualityController === quality) ScreenMirrorController.qualityController = null
            quality = null
        }
    }

    private fun createProjection(
        resultCode: Int,
        resultData: Intent,
        onProjectionStopped: () -> Unit,
    ): MediaProjection {
        val manager = context.getSystemService(MediaProjectionManager::class.java)
        val projection =
            requireNotNull(manager.getMediaProjection(resultCode, resultData)) {
                "Android did not create a MediaProjection session"
            }
        projection.registerCallback(
            object : MediaProjection.Callback() {
                override fun onStop() = onProjectionStopped()
            },
            Handler(Looper.getMainLooper()),
        )
        return projection
    }

    private fun createVirtualDisplay(
        projection: MediaProjection,
        encoder: MediaCodec,
        surface: Surface,
        geometry: CaptureGeometry,
    ): VirtualDisplay =
        requireNotNull(
            projection.createVirtualDisplay(
                "Skein Link mirror",
                geometry.width,
                geometry.height,
                geometry.densityDpi,
                DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                surface,
                null,
                null,
            ),
        ) {
            runCatching { encoder.signalEndOfInputStream() }
            "Android did not create a virtual display"
        }

    private suspend fun drainEncoder(
        encoder: MediaCodec,
        writer: MirrorStreamWriter,
    ) = withContext(Dispatchers.IO) {
        val info = MediaCodec.BufferInfo()
        while (true) {
            coroutineContext.ensureActive()
            val now = SystemClock.elapsedRealtime()
            quality?.bitRate(now)?.takeIf { it != appliedBitRate }?.let { bitRate ->
                encoder.setParameters(Bundle().apply { putInt(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE, bitRate) })
                appliedBitRate = bitRate
                Log.i(TAG, "Adaptive mirror bitrate: $bitRate bps")
            }
            val index = encoder.dequeueOutputBuffer(info, CODEC_DEQUEUE_TIMEOUT_US)
            when {
                index >= 0 -> {
                    val output = requireNotNull(encoder.getOutputBuffer(index))
                    if (info.size > 0) {
                        output.position(info.offset)
                        output.limit(info.offset + info.size)
                        val accessUnit = ByteArray(info.size)
                        output.get(accessUnit)
                        previewDecoder.consume(accessUnit, info.presentationTimeUs, info.flags)
                        val writeStarted = SystemClock.elapsedRealtime()
                        if (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG == 0) {
                            quality?.recordSent(info.presentationTimeUs, writeStarted)
                        }
                        writer.writeAccessUnit(accessUnit, info.presentationTimeUs, info.flags)
                        val finished = SystemClock.elapsedRealtime()
                        if (finished - writeStarted > 250) quality?.congested(finished)
                    }
                    encoder.releaseOutputBuffer(index, false)
                    if (info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0) return@withContext
                }
                index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED ->
                    encoder.outputFormat.let { format ->
                        Log.i(TAG, "H.264 encoder format: $format")
                        previewDecoder.updateFormat(format)
                    }
            }
        }
    }

    private fun createEncoder(
        width: Int,
        height: Int,
        profile: MirrorEncodingProfile,
    ): MediaCodec =
        MediaCodec.createEncoderByType(VIDEO_MIME_TYPE).apply {
            val format =
                MediaFormat.createVideoFormat(VIDEO_MIME_TYPE, width, height).apply {
                    setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
                    setInteger(MediaFormat.KEY_BIT_RATE, profile.bitRate)
                    setInteger(MediaFormat.KEY_FRAME_RATE, profile.frameRate)
                    setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, VIDEO_I_FRAME_INTERVAL_SECONDS)
                    setInteger(MediaFormat.KEY_BITRATE_MODE, MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR)
                    setInteger(MediaFormat.KEY_PRIORITY, 0)
                    setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0)
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                        setInteger(MediaFormat.KEY_LATENCY, 1)
                    }
                }
            configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
        }

    private fun captureGeometry(maximumLongEdge: Int): CaptureGeometry {
        val bounds = context.getSystemService(WindowManager::class.java).maximumWindowMetrics.bounds
        val sourceWidth = bounds.width()
        val sourceHeight = bounds.height()
        val scale = minOf(1f, maximumLongEdge.toFloat() / maxOf(sourceWidth, sourceHeight))
        val width = ((sourceWidth * scale).toInt() / 2 * 2).coerceAtLeast(2)
        val height = ((sourceHeight * scale).toInt() / 2 * 2).coerceAtLeast(2)
        val rotation =
            context
                .getSystemService(DisplayManager::class.java)
                .getDisplay(android.view.Display.DEFAULT_DISPLAY)
                ?.rotation ?: 0
        val rotationDegrees =
            when (rotation) {
                Surface.ROTATION_90 -> 90
                Surface.ROTATION_180 -> 180
                Surface.ROTATION_270 -> 270
                else -> 0
            }
        return CaptureGeometry(width, height, context.resources.configuration.densityDpi, rotationDegrees)
    }
}

private data class CaptureGeometry(
    val width: Int,
    val height: Int,
    val densityDpi: Int,
    val rotationDegrees: Int,
)
