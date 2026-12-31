package com.skeinlink.features.mirror

import android.media.MediaCodec
import android.media.MediaFormat
import android.os.Build
import android.util.Log
import android.view.Surface

private const val TAG = "MirrorPreviewDecoder"
private const val CODEC_BUFFER_TIMEOUT_US = 33_000L

internal class ScreenMirrorPreviewDecoder(
    private val surfaceProvider: () -> Surface?,
) {
    private var decoder: MediaCodec? = null
    private var outputSurface: Surface? = null
    private var format: MediaFormat? = null
    private var waitingForKeyframe = true
    private var dropped = 0L
    private var renderedPts: Long? = null
    private val bufferInfo = MediaCodec.BufferInfo()

    @Synchronized
    fun updateFormat(format: MediaFormat) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            format.setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
        }
        this.format = format
        ensureDecoder()
    }

    @Synchronized
    fun consume(
        accessUnit: ByteArray,
        presentationTimeUs: Long,
        flags: Int,
    ) {
        ensureDecoder()?.let { currentDecoder ->
            val isConfig = flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0
            val isKeyframe = flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0
            if (waitingForKeyframe && !isKeyframe && !isConfig) {
                dropped++
                return
            }
            try {
                drainOutput(currentDecoder)
                if (!queueAccessUnit(currentDecoder, accessUnit, presentationTimeUs, flags)) {
                    dropped++
                    resetDecoder()
                    return
                }
                if (isKeyframe) waitingForKeyframe = false
                drainOutput(currentDecoder)
            } catch (
                @Suppress("TooGenericExceptionCaught") error: Exception,
            ) {
                Log.w(TAG, "Local mirror preview decoder failed", error)
                dropped++
                resetDecoder()
            }
        }
    }

    @Synchronized
    fun release() {
        resetDecoder()
        format = null
    }

    @Synchronized
    fun droppedFrames(): Long = dropped

    @Synchronized
    fun feedbackPresentationTimeUs(receivedPts: Long): Long =
        if (outputSurface?.isValid == true) renderedPts ?: receivedPts else receivedPts

    private fun ensureDecoder(): MediaCodec? {
        val targetSurface = surfaceProvider()?.takeIf { it.isValid }
        val currentFormat = format
        return when {
            targetSurface == null -> {
                resetDecoder()
                null
            }
            decoder != null && outputSurface === targetSurface -> decoder
            currentFormat == null -> null
            else -> {
                resetDecoder()
                createDecoder(currentFormat, targetSurface)
            }
        }
    }

    private fun createDecoder(
        format: MediaFormat,
        targetSurface: Surface,
    ): MediaCodec? =
        try {
            MediaCodec.createDecoderByType(format.getString(MediaFormat.KEY_MIME).orEmpty()).also {
                decoder = it
                it.configure(format, targetSurface, null, 0)
                it.start()
                outputSurface = targetSurface
            }
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            Log.w(TAG, "Could not create the local mirror preview decoder", error)
            resetDecoder()
            null
        }

    private fun queueAccessUnit(
        decoder: MediaCodec,
        accessUnit: ByteArray,
        presentationTimeUs: Long,
        flags: Int,
    ): Boolean {
        val inputIndex = decoder.dequeueInputBuffer(CODEC_BUFFER_TIMEOUT_US)
        if (inputIndex < 0) {
            Log.w(TAG, "Decoder input remained busy; dropping one access unit")
            return false
        }
        val inputBuffer = decoder.getInputBuffer(inputIndex)
        return if (inputBuffer == null || inputBuffer.capacity() < accessUnit.size) {
            if (inputBuffer != null) {
                Log.w(TAG, "Dropping preview frame larger than the decoder input buffer")
            }
            decoder.queueInputBuffer(inputIndex, 0, 0, presentationTimeUs, 0)
            false
        } else {
            inputBuffer.clear()
            inputBuffer.put(accessUnit)
            decoder.queueInputBuffer(inputIndex, 0, accessUnit.size, presentationTimeUs, flags)
            true
        }
    }

    private fun drainOutput(decoder: MediaCodec) {
        while (true) {
            val outputIndex = decoder.dequeueOutputBuffer(bufferInfo, 0)
            if (outputIndex < 0) return
            renderedPts = bufferInfo.presentationTimeUs
            decoder.releaseOutputBuffer(outputIndex, true)
        }
    }

    private fun resetDecoder() {
        val currentDecoder = decoder
        decoder = null
        outputSurface = null
        waitingForKeyframe = true
        runCatching { currentDecoder?.stop() }
        runCatching { currentDecoder?.release() }
    }
}
