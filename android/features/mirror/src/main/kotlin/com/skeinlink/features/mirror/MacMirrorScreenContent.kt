package com.skeinlink.features.mirror

import android.app.Activity
import android.content.Context
import android.content.pm.ActivityInfo
import android.graphics.Bitmap
import android.os.Handler
import android.os.Looper
import android.view.PixelCopy
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.View
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkGradientEnd
import com.skeinlink.design.SkeinLinkGradientStart
import com.skeinlink.design.SkeinLinkIconButton
import com.skeinlink.design.SkeinLinkIcons
import com.skeinlink.design.SkeinLinkSegmentButton
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import java.io.IOException
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

@Composable
internal fun MacMirrorPreview(
    state: MacScreenMirrorState,
    onFullscreen: () -> Unit,
) {
    val aspectRatio =
        if (state.width > 0 && state.height > 0) {
            state.width.toFloat() / state.height
        } else {
            16f / 10f
        }
    val frameBrush =
        Brush.verticalGradient(
            listOf(
                SkeinLinkGradientStart.copy(alpha = 0.14f),
                SkeinLinkGradientEnd.copy(alpha = 0.18f),
            ),
        )
    Column(modifier = Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
        Box(
            modifier =
                Modifier
                    .fillMaxWidth(0.9f)
                    .aspectRatio(aspectRatio)
                    .background(MaterialTheme.colorScheme.surfaceContainer, RoundedCornerShape(20.dp))
                    .padding(8.dp)
                    .clip(RoundedCornerShape(12.dp))
                    .background(frameBrush),
            contentAlignment = Alignment.Center,
        ) {
            MacMirrorPreviewContent(state, onFullscreen)
        }
        Box(
            modifier =
                Modifier
                    .widthIn(min = 96.dp, max = 140.dp)
                    .fillMaxWidth(0.24f)
                    .height(7.dp)
                    .background(MaterialTheme.colorScheme.onSurface.copy(alpha = 0.18f), CircleShape),
        )
    }
}

@Composable
private fun BoxScope.MacMirrorPreviewContent(
    state: MacScreenMirrorState,
    onFullscreen: () -> Unit,
) {
    if (state.stage == ScreenMirrorStage.STREAMING) {
        MacMirrorPreviewSurface(Modifier.fillMaxSize())
        SkeinLinkIconButton(
            description = stringResource(R.string.mirror_fullscreen),
            camera = true,
            onClick = onFullscreen,
            modifier =
                Modifier
                    .align(Alignment.TopEnd)
                    .padding(8.dp),
        ) {
            Icon(
                painter = painterResource(R.drawable.ic_screen_mirror_fullscreen),
                contentDescription = stringResource(R.string.mirror_fullscreen),
                tint = Color.White,
            )
        }
    } else {
        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            if (state.stage == ScreenMirrorStage.CONNECTING) {
                CircularProgressIndicator(modifier = Modifier.size(30.dp), strokeWidth = 2.dp)
            }
            Icon(
                painter = painterResource(R.drawable.ic_screen_mirror_status),
                contentDescription = null,
                modifier = Modifier.size(34.dp),
            )
            Text(
                text = stringResource(R.string.mac_mirror_waiting_preview, activePeerLabel()),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = TextAlign.Center,
            )
        }
    }
}

@Composable
private fun MacMirrorPreviewSurface(
    modifier: Modifier = Modifier,
    onViewReady: (SurfaceView?) -> Unit = {},
) {
    val context = LocalContext.current
    val surfaceView = remember { SurfaceView(context) }
    DisposableEffect(surfaceView) {
        onViewReady(surfaceView)
        val callback =
            object : SurfaceHolder.Callback {
                override fun surfaceCreated(holder: SurfaceHolder) {
                    MacScreenMirrorController.attachPreviewSurface(holder.surface)
                }

                override fun surfaceChanged(
                    holder: SurfaceHolder,
                    format: Int,
                    width: Int,
                    height: Int,
                ) {
                    MacScreenMirrorController.attachPreviewSurface(holder.surface)
                }

                override fun surfaceDestroyed(holder: SurfaceHolder) {
                    MacScreenMirrorController.detachPreviewSurface(holder.surface)
                }
            }
        surfaceView.holder.addCallback(callback)
        onDispose {
            onViewReady(null)
            surfaceView.holder.removeCallback(callback)
            MacScreenMirrorController.detachPreviewSurface(surfaceView.holder.surface)
        }
    }
    AndroidView(factory = { surfaceView }, modifier = modifier)
}

@Composable
internal fun MacMirrorFullscreen(onBack: () -> Unit) {
    val state by MacScreenMirrorController.state.collectAsStateWithLifecycle()
    val context = LocalContext.current
    val view = LocalView.current
    val activity = context as? Activity
    val scope = rememberCoroutineScope()
    val storage = remember { MirrorScreenshotStorage.getInstance(context) }
    var previewView by remember { mutableStateOf<SurfaceView?>(null) }
    var scale by remember { mutableFloatStateOf(1f) }
    var translation by remember { mutableStateOf(Offset.Zero) }
    var remoteVisible by remember { mutableStateOf(false) }
    val handleBack = {
        if (remoteVisible) remoteVisible = false else onBack()
    }
    BackHandler(onBack = handleBack)
    LaunchedEffect(state.stage) {
        if (state.stage != ScreenMirrorStage.STREAMING) remoteVisible = false
    }
    FullscreenSystemUiEffect(activity, view)
    Box(modifier = Modifier.fillMaxSize().background(Color.Black)) {
        FullscreenMirrorCanvas(
            state = state,
            scale = scale,
            translation = translation,
            onTransform = { zoom, pan ->
                scale = (scale * zoom).coerceIn(1f, 4f)
                translation = if (scale == 1f) Offset.Zero else translation + pan
            },
            onViewReady = { previewView = it },
        )
        FullscreenControls(
            remoteAvailable = state.stage == ScreenMirrorStage.STREAMING,
            remoteVisible = remoteVisible,
            onBack = handleBack,
            onRemote = { remoteVisible = !remoteVisible },
            onReset = {
                scale = 1f
                translation = Offset.Zero
            },
            onScreenshot = {
                previewView?.let { saveScreenshot(context, it, storage, scope) }
            },
        )
        MirrorQualityInfoButton(
            modifier = Modifier.align(Alignment.BottomEnd).padding(16.dp),
            camera = true,
        )
        if (remoteVisible) {
            FullscreenRemotePanel(streaming = state.stage == ScreenMirrorStage.STREAMING)
        }
    }
}

@Composable
private fun FullscreenMirrorCanvas(
    state: MacScreenMirrorState,
    scale: Float,
    translation: Offset,
    onTransform: (Float, Offset) -> Unit,
    onViewReady: (SurfaceView?) -> Unit,
) {
    BoxWithConstraints(modifier = Modifier.fillMaxSize()) {
        val aspectRatio = state.aspectRatio
        val fittedSize =
            if (maxWidth / maxHeight > aspectRatio) {
                Modifier.fillMaxHeight().aspectRatio(aspectRatio)
            } else {
                Modifier.fillMaxWidth().aspectRatio(aspectRatio)
            }
        MacMirrorPreviewSurface(
            modifier =
                fittedSize
                    .align(Alignment.Center)
                    .graphicsLayer {
                        scaleX = scale
                        scaleY = scale
                        translationX = translation.x
                        translationY = translation.y
                    }.pointerInput(Unit) {
                        detectTransformGestures { _, pan, zoom, _ ->
                            onTransform(zoom, pan)
                        }
                    },
            onViewReady = onViewReady,
        )
    }
}

@Composable
private fun BoxScope.FullscreenControls(
    remoteAvailable: Boolean,
    remoteVisible: Boolean,
    onBack: () -> Unit,
    onRemote: () -> Unit,
    onReset: () -> Unit,
    onScreenshot: () -> Unit,
) {
    SkeinLinkIconButton(
        description = stringResource(R.string.mirror_back),
        onClick = onBack,
        camera = true,
        modifier =
            Modifier
                .align(Alignment.TopStart)
                .padding(16.dp),
    ) {
        Icon(
            imageVector = SkeinLinkIcons.Back,
            contentDescription = stringResource(R.string.mirror_back),
            tint = Color.White,
        )
    }
    Row(
        modifier =
            Modifier
                .align(Alignment.TopEnd)
                .padding(16.dp)
                .widthIn(max = 440.dp)
                .fillMaxWidth(0.72f),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        if (remoteAvailable) {
            SkeinLinkSegmentButton(
                text = stringResource(R.string.mirror_remote_control),
                selected = remoteVisible,
                onClick = onRemote,
                modifier = Modifier.weight(1f),
                camera = true,
            )
        }
        SkeinLinkSegmentButton("1:1", false, onReset, Modifier.width(76.dp), camera = true)
        SkeinLinkIconButton(
            description = stringResource(R.string.mirror_screenshot),
            onClick = onScreenshot,
            camera = true,
        ) {
            Icon(
                painter = painterResource(R.drawable.ic_screen_mirror_screenshot),
                contentDescription = stringResource(R.string.mirror_screenshot),
                tint = Color.White,
            )
        }
    }
}

@Composable
private fun FullscreenSystemUiEffect(
    activity: Activity?,
    view: View,
) {
    val previousOrientation =
        rememberSaveable { activity?.requestedOrientation ?: ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED }
    DisposableEffect(activity, view) {
        activity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        activity?.window?.let { window ->
            WindowCompat.getInsetsController(window, view).hide(WindowInsetsCompat.Type.systemBars())
        }
        onDispose {
            if (activity?.isChangingConfigurations != true) {
                activity?.requestedOrientation = previousOrientation
                activity?.window?.let { window ->
                    WindowCompat.getInsetsController(window, view).show(WindowInsetsCompat.Type.systemBars())
                }
            }
        }
    }
}

private val MacScreenMirrorState.aspectRatio: Float
    get() = if (width > 0 && height > 0) width.toFloat() / height else 16f / 10f

private fun saveScreenshot(
    context: Context,
    surface: SurfaceView,
    storage: MirrorScreenshotStorage,
    scope: CoroutineScope,
) {
    scope.launch {
        runCatching {
            val bitmap = copySurface(surface)
            try {
                storage.save(bitmap)
            } finally {
                bitmap.recycle()
            }
        }.onSuccess {
            Toast.makeText(context, R.string.mirror_screenshot_saved, Toast.LENGTH_SHORT).show()
        }.onFailure {
            Toast.makeText(context, R.string.mirror_screenshot_failed, Toast.LENGTH_SHORT).show()
        }
    }
}

private suspend fun copySurface(surfaceView: SurfaceView): Bitmap {
    if (surfaceView.width <= 0 || surfaceView.height <= 0) throw IOException("Preview is not ready")
    val bitmap = Bitmap.createBitmap(surfaceView.width, surfaceView.height, Bitmap.Config.ARGB_8888)
    return suspendCancellableCoroutine { continuation ->
        PixelCopy.request(
            surfaceView,
            bitmap,
            { result ->
                if (result == PixelCopy.SUCCESS) {
                    continuation.resume(bitmap)
                } else {
                    bitmap.recycle()
                    continuation.resumeWithException(IOException("PixelCopy failed: $result"))
                }
            },
            Handler(Looper.getMainLooper()),
        )
    }
}

@Composable
internal fun MacMirrorActionButton(
    stage: ScreenMirrorStage,
    lanConnected: Boolean,
    onRequest: () -> Unit,
    onStop: () -> Unit,
) {
    val active = stage == ScreenMirrorStage.CONNECTING || stage == ScreenMirrorStage.STREAMING
    SkeinLinkButton(
        onClick = if (active) onStop else onRequest,
        enabled = active || lanConnected,
        modifier = Modifier.fillMaxWidth(0.96f).widthIn(max = 440.dp).heightIn(min = 52.dp),
    ) {
        Text(
            text =
                if (active) {
                    stringResource(R.string.mirror_stop)
                } else {
                    stringResource(R.string.mac_mirror_request, activePeerLabel())
                },
            fontSize = 14.sp,
            fontWeight = FontWeight.SemiBold,
            textAlign = androidx.compose.ui.text.style.TextAlign.Center,
        )
    }
}
