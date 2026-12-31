package com.skeinlink.features.notifications

import android.content.ComponentName
import android.content.Context
import android.database.ContentObserver
import android.graphics.Bitmap
import android.media.AudioManager
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.util.Log
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.io.ByteArrayOutputStream
import kotlin.math.abs

private const val MUSIC_TAG = "SkeinMusicSession"

@Suppress("TooManyFunctions")
object MusicSessionBridge {
    private val handler = Handler(Looper.getMainLooper())
    private val emptyState = Message.MusicState("", "", "", "", "", false, false, false, false, 0, 0)
    private val mutableState = MutableStateFlow(emptyState)
    val state: StateFlow<Message.MusicState> = mutableState

    private var manager: MediaSessionManager? = null
    private var appContext: Context? = null
    private var listenerOwner: SkeinNotificationListenerService? = null

    @Volatile
    private var audioManager: AudioManager? = null
    private var observingVolume = false
    private val volumeObserver =
        object : ContentObserver(handler) {
            override fun onChange(selfChange: Boolean) = publish(activeControllers)
        }

    @Volatile private var selectedController: MediaController? = null
    private var cachedArtworkSource: Bitmap? = null
    private var cachedArtworkJpeg = byteArrayOf()
    private var lastPublishedAtMs = 0L
    private var activeControllers: List<MediaController> = emptyList()
    private val callbacks = mutableListOf<Pair<MediaController, MediaController.Callback>>()
    private val seenCommands = LinkedHashMap<String, Long>()
    private val sessionsChanged =
        MediaSessionManager.OnActiveSessionsChangedListener { sessions ->
            observe(sessions.orEmpty())
        }

    fun attach(listener: SkeinNotificationListenerService) {
        handler.post {
            detachOnMain()
            listenerOwner = listener
            val source = listener.applicationContext
            val service = ComponentName(source, SkeinNotificationListenerService::class.java)
            val mediaManager = source.getSystemService(MediaSessionManager::class.java) ?: return@post
            try {
                mediaManager.addOnActiveSessionsChangedListener(sessionsChanged, service, handler)
                manager = mediaManager
                appContext = source
                audioManager = source.getSystemService(AudioManager::class.java)
                source.contentResolver.registerContentObserver(Settings.System.CONTENT_URI, true, volumeObserver)
                observingVolume = true
                observe(mediaManager.getActiveSessions(service))
            } catch (error: SecurityException) {
                Log.w(MUSIC_TAG, "Media-session access is unavailable", error)
                detachOnMain()
            }
        }
    }

    fun detach(listener: SkeinNotificationListenerService) {
        handler.post {
            if (listenerOwner === listener) detachOnMain()
        }
    }

    @Synchronized
    @Suppress("CyclomaticComplexMethod", "ReturnCount", "TooGenericExceptionCaught")
    fun perform(command: Message.MusicCommand): Boolean {
        val now = System.currentTimeMillis()
        if (command.requestId.isBlank() || command.createdAt !in (now - 30_000)..(now + 30_000)) return false
        seenCommands.entries.removeAll { it.value < now - 60_000 }
        if (seenCommands.containsKey(command.requestId)) return false
        val controller = selectedController ?: return false
        val current = mutableState.value
        if (command.sessionId != current.sessionId || current.sessionId.isEmpty()) return false
        if (sessionId(controller) != current.sessionId) return false
        val playback = controller.playbackState ?: return false
        val actions = playback.actions
        val controls = controller.transportControls
        val reaction =
            when (command.action) {
                "like" -> playback.reactionAction(MusicReactionKind.LIKE)
                "dislike" -> playback.reactionAction(MusicReactionKind.DISLIKE)
                else -> null
            }
        val durationMs = controller.metadata?.getLong(MediaMetadata.METADATA_KEY_DURATION) ?: 0L
        val volume = if (command.action == "volume") volumeState(controller) else null
        val allowed =
            when (command.action) {
                "play" -> actions.hasAny(PlaybackState.ACTION_PLAY, PlaybackState.ACTION_PLAY_PAUSE)
                "pause" -> actions.hasAny(PlaybackState.ACTION_PAUSE, PlaybackState.ACTION_PLAY_PAUSE)
                "previous" -> actions.hasAny(PlaybackState.ACTION_SKIP_TO_PREVIOUS)
                "next" -> actions.hasAny(PlaybackState.ACTION_SKIP_TO_NEXT)
                "like", "dislike" -> reaction != null
                "seek" -> canSeek(actions, durationMs, command.positionMs)
                "volume" -> volume?.canSet == true && command.volumeLevel?.let { it in volume.min..volume.max } == true
                else -> false
            }
        if (!allowed) return false
        seenCommands[command.requestId] = now
        return try {
            when (command.action) {
                "play" -> controls.play()
                "pause" -> controls.pause()
                "previous" -> controls.skipToPrevious()
                "next" -> controls.skipToNext()
                "like", "dislike" -> reaction?.let { controls.sendCustomAction(it.action, it.extras) }
                "seek" -> command.positionMs?.let(controls::seekTo)
                "volume" -> {
                    val level = requireNotNull(command.volumeLevel)
                    requireNotNull(audioManager).setStreamVolume(AudioManager.STREAM_MUSIC, level, 0)
                    handler.post { publish(activeControllers) }
                }
            }
            true
        } catch (error: RuntimeException) {
            Log.w(MUSIC_TAG, "Current media session rejected remote control", error)
            false
        }
    }

    private fun observe(controllers: List<MediaController>) {
        callbacks.forEach { (controller, callback) -> controller.unregisterCallback(callback) }
        callbacks.clear()
        activeControllers = controllers
        controllers.forEach { controller ->
            val callback =
                object : MediaController.Callback() {
                    override fun onPlaybackStateChanged(state: PlaybackState?) = publish(activeControllers)

                    override fun onMetadataChanged(metadata: MediaMetadata?) = publish(activeControllers)

                    override fun onAudioInfoChanged(info: MediaController.PlaybackInfo) = publish(activeControllers)

                    override fun onSessionDestroyed() = refresh()
                }
            controller.registerCallback(callback, handler)
            callbacks += controller to callback
        }
        publish(controllers)
    }

    private fun refresh() {
        val source = appContext ?: return
        val service = ComponentName(source, SkeinNotificationListenerService::class.java)
        try {
            observe(manager?.getActiveSessions(service).orEmpty())
        } catch (error: SecurityException) {
            Log.w(MUSIC_TAG, "Media-session access was revoked", error)
            detachOnMain()
        }
    }

    @Suppress("CyclomaticComplexMethod", "LongMethod")
    private fun publish(controllers: List<MediaController>) {
        val selected =
            controllers.firstOrNull { it.playbackState?.state == PlaybackState.STATE_PLAYING && it.hasTitle() }
                ?: controllers.firstOrNull { it.playbackState?.state == PlaybackState.STATE_PAUSED && it.hasTitle() }
        selectedController = selected
        if (selected == null) {
            mutableState.value = emptyState
            return
        }
        val metadata = selected.metadata
        val playback = selected.playbackState
        val actions = playback?.actions ?: 0L
        val like = playback?.reactionAction(MusicReactionKind.LIKE)
        val dislike = playback?.reactionAction(MusicReactionKind.DISLIKE)
        val volume = volumeState(selected)
        val packageName = selected.packageName
        val title =
            metadata?.getString(MediaMetadata.METADATA_KEY_TITLE)
                ?: metadata?.getString(MediaMetadata.METADATA_KEY_DISPLAY_TITLE).orEmpty()
        val artist =
            metadata?.getString(MediaMetadata.METADATA_KEY_ARTIST)
                ?: metadata?.getString(MediaMetadata.METADATA_KEY_ALBUM_ARTIST).orEmpty()
        val next =
            Message.MusicState(
                sessionId = sessionId(selected),
                packageName = packageName,
                appName = appLabel(packageName).take(80),
                title = title.take(160),
                artist = artist.take(160),
                isPlaying = playback?.state == PlaybackState.STATE_PLAYING,
                canPlayPause =
                    actions.hasAny(
                        PlaybackState.ACTION_PLAY,
                        PlaybackState.ACTION_PAUSE,
                        PlaybackState.ACTION_PLAY_PAUSE,
                    ),
                canSkipPrevious = actions.hasAny(PlaybackState.ACTION_SKIP_TO_PREVIOUS),
                canSkipNext = actions.hasAny(PlaybackState.ACTION_SKIP_TO_NEXT),
                canSeekTo = actions.hasAny(PlaybackState.ACTION_SEEK_TO),
                canSetVolume = volume?.canSet == true,
                volumeLevel = volume?.current ?: 0,
                volumeMin = volume?.min ?: 0,
                volumeMax = volume?.max ?: 0,
                canLike = like != null,
                canDislike = dislike != null,
                isLiked = like?.let { musicReactionSelected(it.name.toString()) } == true,
                isDisliked = dislike?.let { musicReactionSelected(it.name.toString()) } == true,
                positionMs = playback?.position?.coerceAtLeast(0) ?: 0,
                durationMs = metadata?.getLong(MediaMetadata.METADATA_KEY_DURATION)?.coerceAtLeast(0) ?: 0,
                artworkJpeg = artwork(metadata),
            )
        val previous = mutableState.value
        val now = System.currentTimeMillis()
        val expectedPosition = previous.positionMs + if (previous.isPlaying) now - lastPublishedAtMs else 0L
        val detailsChanged =
            next.copy(positionMs = previous.positionMs, artworkJpeg = previous.artworkJpeg) != previous ||
                !next.artworkJpeg.contentEquals(previous.artworkJpeg)
        if (detailsChanged || abs(next.positionMs - expectedPosition) > 3_000 || now - lastPublishedAtMs >= 15_000
        ) {
            mutableState.value = next
            lastPublishedAtMs = now
        }
    }

    private fun appLabel(packageName: String): String {
        val source = appContext ?: return packageName
        return try {
            source.packageManager
                .getApplicationLabel(
                    source.packageManager.getApplicationInfo(packageName, 0),
                ).toString()
        } catch (_: android.content.pm.PackageManager.NameNotFoundException) {
            packageName
        }
    }

    @Suppress("ReturnCount")
    private fun artwork(metadata: MediaMetadata?): ByteArray {
        val bitmap =
            metadata?.getBitmap(MediaMetadata.METADATA_KEY_ALBUM_ART)
                ?: metadata?.getBitmap(MediaMetadata.METADATA_KEY_ART)
        if (bitmap === cachedArtworkSource) return cachedArtworkJpeg
        cachedArtworkSource = bitmap
        if (bitmap == null) {
            cachedArtworkJpeg = byteArrayOf()
            return cachedArtworkJpeg
        }
        val side = 72
        val scale = minOf(1f, side.toFloat() / maxOf(bitmap.width, bitmap.height))
        val scaled =
            if (scale < 1f) {
                Bitmap.createScaledBitmap(
                    bitmap,
                    (bitmap.width * scale).toInt().coerceAtLeast(1),
                    (bitmap.height * scale).toInt().coerceAtLeast(1),
                    true,
                )
            } else {
                bitmap
            }
        val output = ByteArrayOutputStream()
        scaled.compress(Bitmap.CompressFormat.JPEG, 65, output)
        if (scaled !== bitmap) scaled.recycle()
        cachedArtworkJpeg = output.toByteArray().takeIf { it.size <= 6_144 } ?: byteArrayOf()
        return cachedArtworkJpeg
    }

    private fun detachOnMain() {
        if (observingVolume) appContext?.contentResolver?.unregisterContentObserver(volumeObserver)
        observingVolume = false
        callbacks.forEach { (controller, callback) -> controller.unregisterCallback(callback) }
        callbacks.clear()
        activeControllers = emptyList()
        manager?.removeOnActiveSessionsChangedListener(sessionsChanged)
        manager = null
        appContext = null
        audioManager = null
        listenerOwner = null
        selectedController = null
        cachedArtworkSource = null
        cachedArtworkJpeg = byteArrayOf()
        lastPublishedAtMs = 0L
        mutableState.value = emptyState
    }

    private fun MediaController.hasTitle(): Boolean =
        !metadata?.getString(MediaMetadata.METADATA_KEY_TITLE).isNullOrBlank() ||
            !metadata?.getString(MediaMetadata.METADATA_KEY_DISPLAY_TITLE).isNullOrBlank()

    private fun sessionId(controller: MediaController): String =
        "${controller.packageName}:${controller.sessionToken.hashCode()}"

    private fun PlaybackState.reactionAction(kind: MusicReactionKind): PlaybackState.CustomAction? =
        customActions.firstOrNull { musicReactionKind(it.action, it.name.toString()) == kind }

    private fun canSeek(
        actions: Long,
        durationMs: Long,
        positionMs: Long?,
    ): Boolean =
        durationMs > 0 &&
            positionMs != null &&
            positionMs in 0..durationMs &&
            actions.hasAny(PlaybackState.ACTION_SEEK_TO)

    private data class VolumeState(
        val min: Int,
        val max: Int,
        val current: Int,
        val canSet: Boolean,
    )

    @Suppress("ReturnCount")
    private fun volumeState(controller: MediaController): VolumeState? {
        val info = controller.playbackInfo ?: return null
        if (info.playbackType != MediaController.PlaybackInfo.PLAYBACK_TYPE_LOCAL) return null
        val audio = audioManager ?: return null
        val min = audio.getStreamMinVolume(AudioManager.STREAM_MUSIC)
        val max = audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC)
        return VolumeState(
            min = min,
            max = max,
            current = audio.getStreamVolume(AudioManager.STREAM_MUSIC),
            canSet = !audio.isVolumeFixed && max > min,
        )
    }

    private fun Long.hasAny(vararg flags: Long): Boolean = flags.any { this and it != 0L }
}
