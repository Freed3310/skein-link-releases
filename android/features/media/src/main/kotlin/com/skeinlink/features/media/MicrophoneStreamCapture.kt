package com.skeinlink.features.media

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.pm.PackageManager
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.util.Log
import androidx.core.content.ContextCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import javax.net.ssl.SSLSocket

private const val TAG = "MediaMicrophone"

private const val SAMPLE_RATE = 48_000
private const val CHANNEL_COUNT = 1
private const val BYTES_PER_SAMPLE = 2

internal class MicrophoneStreamCapture(
    private val context: Context,
) {
    private var socket: SSLSocket? = null
    private var recorder: AudioRecord? = null

    @SuppressLint("MissingPermission")
    suspend fun run(
        host: String,
        fingerprint: String,
        onStreaming: () -> Unit,
    ) = withContext(Dispatchers.IO) {
        requirePermission()
        val minimum =
            AudioRecord.getMinBufferSize(
                SAMPLE_RATE,
                AudioFormat.CHANNEL_IN_MONO,
                AudioFormat.ENCODING_PCM_16BIT,
            )
        check(minimum > 0) { "Android microphone does not support 48 kHz PCM" }
        val bufferSize = maxOf(minimum * 2, 9_600)
        val audioRecord =
            AudioRecord
                .Builder()
                .setAudioSource(MediaRecorder.AudioSource.MIC)
                .setAudioFormat(
                    AudioFormat
                        .Builder()
                        .setSampleRate(SAMPLE_RATE)
                        .setChannelMask(AudioFormat.CHANNEL_IN_MONO)
                        .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                        .build(),
                ).setBufferSizeInBytes(bufferSize)
                .build()
        check(audioRecord.state == AudioRecord.STATE_INITIALIZED) {
            audioRecord.release()
            "Android could not initialize the microphone"
        }
        recorder = audioRecord
        Log.i(TAG, "Connecting microphone stream to $host:$MICROPHONE_STREAM_PORT")
        val securedSocket =
            runCatching {
                connectMediaDeviceSocket(context, host, MICROPHONE_STREAM_PORT, fingerprint)
            }.onFailure { Log.e(TAG, "Microphone socket failed: $it") }.getOrThrow()
        Log.i(TAG, "Microphone stream connected")
        socket = securedSocket
        val writer = MicrophoneStreamWriter(securedSocket.outputStream)
        writer.writeHeader(SAMPLE_RATE, CHANNEL_COUNT, BYTES_PER_SAMPLE)
        val buffer = ByteArray(bufferSize)
        audioRecord.startRecording()
        onStreaming()
        var sentChunks = 0L
        while (true) {
            coroutineContext.ensureActive()
            val count = audioRecord.read(buffer, 0, buffer.size, AudioRecord.READ_BLOCKING)
            check(count >= 0) { "Microphone read failed with code $count" }
            requirePermission()
            if (count > 0) {
                writer.writePcm(buffer, count)
                sentChunks += 1
                if (sentChunks == 1L) Log.i(TAG, "First microphone chunk sent ($count bytes)")
            }
        }
    }

    private fun requirePermission() {
        check(
            ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) ==
                PackageManager.PERMISSION_GRANTED,
        ) { "Microphone permission was not granted" }
    }

    fun release() {
        runCatching { recorder?.stop() }
        runCatching { recorder?.release() }
        recorder = null
        runCatching { socket?.close() }
        socket = null
    }
}
