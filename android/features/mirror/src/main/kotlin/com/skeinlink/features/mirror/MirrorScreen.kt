package com.skeinlink.features.mirror

import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.activity.compose.BackHandler
import androidx.compose.animation.Crossfade
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.design.SkeinLinkButton
import com.skeinlink.design.SkeinLinkColors
import com.skeinlink.design.SkeinLinkEasing
import com.skeinlink.design.SkeinLinkGradientEnd
import com.skeinlink.design.SkeinLinkGradientStart
import com.skeinlink.design.SkeinLinkScreen
import com.skeinlink.design.SkeinLinkSegmentButton
import com.skeinlink.design.SkeinLinkTopBar
import com.skeinlink.design.skeinLinkHeadingInset
import kotlinx.coroutines.delay
import java.util.Locale

private val MIRROR_SOURCE_MIN_HEIGHT = 220.dp

@Composable
@Suppress("LongMethod", "CyclomaticComplexMethod")
fun MirrorScreen(
    deviceName: String,
    lanConnected: Boolean,
    transportLabel: String,
    initialSource: String?,
    onRequestProjection: () -> Unit,
    onStop: () -> Unit,
    onRequestMacStream: () -> Unit,
    onStopMacStream: () -> Unit,
    onBack: () -> Unit,
) {
    val androidState by ScreenMirrorController.state.collectAsStateWithLifecycle()
    val macState by MacScreenMirrorController.state.collectAsStateWithLifecycle()
    var selected by
        rememberSaveable {
            mutableStateOf(
                resolveMirrorSource(
                    current = null,
                    initialSource = initialSource,
                    androidActive = androidState.stage.isActive,
                    macActive = macState.stage.isActive,
                ),
            )
        }
    var fullscreenMac by rememberSaveable { mutableStateOf(false) }
    LaunchedEffect(initialSource, androidState.stage, macState.stage) {
        selected =
            resolveMirrorSource(
                current = selected,
                initialSource = initialSource,
                androidActive = androidState.stage.isActive,
                macActive = macState.stage.isActive,
            )
    }
    if (fullscreenMac) {
        MacMirrorFullscreen(onBack = { fullscreenMac = false })
        return
    }
    BackHandler(onBack = onBack)
    SkeinLinkScreen {
        Column(
            modifier =
                Modifier
                    .fillMaxSize()
                    .windowInsetsPadding(WindowInsets.safeDrawing)
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 20.dp, vertical = 12.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            MirrorTopBar(onBack)
            Spacer(modifier = Modifier.height(16.dp))
            MirrorConnectionStatus(deviceName, lanConnected, transportLabel)
            Text(
                text = stringResource(R.string.mirror_choose_source),
                modifier = Modifier.fillMaxWidth().skeinLinkHeadingInset().padding(top = 16.dp, bottom = 10.dp),
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodyMedium,
            )
            MirrorSourceTabs(
                selected = selected,
                androidLocked = macState.stage.isActive,
                macLocked = androidState.stage.isActive,
                onSelectAndroid = { selected = MirrorSource.ANDROID },
                onSelectMac = { selected = MirrorSource.MAC },
            )
            Spacer(modifier = Modifier.height(16.dp))
            Crossfade(
                targetState = selected,
                modifier =
                    Modifier
                        .fillMaxWidth()
                        .heightIn(min = MIRROR_SOURCE_MIN_HEIGHT)
                        .animateContentSize(animationSpec = tween(280, easing = SkeinLinkEasing)),
                animationSpec = tween(240, easing = SkeinLinkEasing),
                label = "mirrorSource",
            ) { source ->
                Box(
                    modifier = Modifier.fillMaxWidth(),
                    contentAlignment = Alignment.Center,
                ) {
                    when (source) {
                        MirrorSource.ANDROID -> MirrorPreview(androidState.stage)
                        MirrorSource.MAC -> MacMirrorPreview(macState, onFullscreen = { fullscreenMac = true })
                        null -> MirrorSourcePlaceholder()
                    }
                }
            }
            Spacer(modifier = Modifier.height(20.dp))
            val selectedError =
                when (selected) {
                    MirrorSource.ANDROID -> androidState.error
                    MirrorSource.MAC -> macState.error
                    null -> null
                }
            if (selectedError != null) {
                Text(
                    text = stringResource(R.string.mirror_error, selectedError),
                    color = MaterialTheme.colorScheme.error,
                    textAlign = TextAlign.Center,
                )
                Spacer(modifier = Modifier.height(18.dp))
            }
            val selectedStage =
                when (selected) {
                    MirrorSource.ANDROID -> androidState.stage
                    MirrorSource.MAC -> macState.stage
                    null -> ScreenMirrorStage.IDLE
                }
            if (selectedStage == ScreenMirrorStage.STREAMING) {
                BroadcastBadge(
                    startedAtMillis =
                        when (selected) {
                            MirrorSource.ANDROID -> androidState.startedAtMillis
                            MirrorSource.MAC -> macState.startedAtMillis
                            null -> null
                        },
                )
                Spacer(modifier = Modifier.height(18.dp))
            }
            when (selected) {
                MirrorSource.ANDROID ->
                    MirrorActionButton(androidState.stage, lanConnected, onRequestProjection, onStop)
                MirrorSource.MAC ->
                    MacMirrorActionButton(
                        stage = macState.stage,
                        lanConnected = lanConnected,
                        onRequest = onRequestMacStream,
                        onStop = onStopMacStream,
                    )
                null -> Unit
            }
            if (selected == MirrorSource.ANDROID && !androidState.stage.isActive) {
                MirrorRemoteStartInstructions()
            }
        }
    }
}

private val ScreenMirrorStage.isActive: Boolean
    get() = this == ScreenMirrorStage.CONNECTING || this == ScreenMirrorStage.STREAMING

@Composable
private fun MirrorSourceTabs(
    selected: MirrorSource?,
    androidLocked: Boolean,
    macLocked: Boolean,
    onSelectAndroid: () -> Unit,
    onSelectMac: () -> Unit,
) {
    Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        MirrorSourceButton(
            text = stringResource(R.string.mirror_source_android),
            selected = selected == MirrorSource.ANDROID,
            enabled = !androidLocked,
            onClick = onSelectAndroid,
            modifier = Modifier.weight(1f),
        )
        MirrorSourceButton(
            text = stringResource(R.string.mirror_source_mac, activePeerLabel()),
            selected = selected == MirrorSource.MAC,
            enabled = !macLocked,
            onClick = onSelectMac,
            modifier = Modifier.weight(1f),
        )
    }
}

@Composable
private fun MirrorSourceButton(
    text: String,
    selected: Boolean,
    enabled: Boolean,
    onClick: () -> Unit,
    modifier: Modifier,
) {
    SkeinLinkSegmentButton(text, selected, onClick, modifier, enabled)
}

@Composable
private fun MirrorSourcePlaceholder() {
    Box(
        modifier = Modifier.fillMaxWidth().height(MIRROR_SOURCE_MIN_HEIGHT),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text = stringResource(R.string.mirror_select_source),
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            textAlign = TextAlign.Center,
        )
    }
}

@Composable
private fun MirrorTopBar(onBack: () -> Unit) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        SkeinLinkTopBar(
            stringResource(R.string.mirror_title),
            stringResource(R.string.mirror_back),
            onBack,
            Modifier.weight(1f),
        )
        MirrorQualityInfoButton()
    }
}

@Composable
private fun MirrorPreview(stage: ScreenMirrorStage) {
    Box(
        modifier =
            Modifier
                .fillMaxWidth(0.58f)
                .heightIn(max = 510.dp)
                .aspectRatio(9f / 19f, matchHeightConstraintsFirst = true)
                .background(MaterialTheme.colorScheme.surfaceContainer, RoundedCornerShape(30.dp))
                .padding(9.dp)
                .background(
                    brush =
                        Brush.verticalGradient(
                            listOf(
                                SkeinLinkGradientStart.copy(alpha = 0.14f),
                                SkeinLinkGradientEnd.copy(alpha = 0.18f),
                            ),
                        ),
                    shape = RoundedCornerShape(24.dp),
                ),
        contentAlignment = Alignment.Center,
    ) {
        if (stage == ScreenMirrorStage.STREAMING) {
            MirrorPreviewSurface(
                modifier = Modifier.fillMaxSize().clip(RoundedCornerShape(24.dp)),
            )
            return@Box
        }
        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            if (stage == ScreenMirrorStage.CONNECTING) {
                CircularProgressIndicator(
                    modifier = Modifier.size(30.dp),
                    strokeWidth = 2.dp,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            } else {
                Icon(
                    painter = painterResource(R.drawable.ic_screen_mirror_status),
                    contentDescription = null,
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.size(32.dp),
                )
            }
            Text(
                text = stringResource(R.string.mirror_preview_placeholder),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = TextAlign.Center,
            )
        }
    }
}

@Composable
private fun MirrorPreviewSurface(modifier: Modifier = Modifier) {
    val context = LocalContext.current
    val surfaceView = remember { SurfaceView(context) }
    DisposableEffect(surfaceView) {
        val callback =
            object : SurfaceHolder.Callback {
                override fun surfaceCreated(holder: SurfaceHolder) {
                    ScreenMirrorController.attachPreviewSurface(holder.surface)
                }

                override fun surfaceChanged(
                    holder: SurfaceHolder,
                    format: Int,
                    width: Int,
                    height: Int,
                ) {
                    ScreenMirrorController.attachPreviewSurface(holder.surface)
                }

                override fun surfaceDestroyed(holder: SurfaceHolder) {
                    ScreenMirrorController.detachPreviewSurface(holder.surface)
                }
            }
        surfaceView.holder.addCallback(callback)
        onDispose {
            surfaceView.holder.removeCallback(callback)
            ScreenMirrorController.detachPreviewSurface(surfaceView.holder.surface)
        }
    }
    AndroidView(factory = { surfaceView }, modifier = modifier)
}

@Composable
private fun MirrorConnectionStatus(
    deviceName: String,
    lanConnected: Boolean,
    transportLabel: String,
) {
    Row(
        modifier = Modifier.fillMaxWidth().skeinLinkHeadingInset(),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            modifier =
                Modifier
                    .size(7.dp)
                    .clip(CircleShape)
                    .background(
                        if (lanConnected) {
                            SkeinLinkColors.ConnectedDot
                        } else {
                            MaterialTheme.colorScheme.onSurfaceVariant
                        },
                    ),
        )
        Text(
            text =
                if (lanConnected) {
                    stringResource(R.string.mirror_connected_to, deviceName, transportLabel)
                } else {
                    stringResource(R.string.mirror_lan_required)
                },
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.bodyMedium,
        )
    }
}

@Composable
private fun BroadcastBadge(startedAtMillis: Long?) {
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(startedAtMillis) {
        while (true) {
            now = System.currentTimeMillis()
            delay(1_000)
        }
    }
    val elapsedSeconds = ((now - (startedAtMillis ?: now)) / 1_000).coerceAtLeast(0)
    val elapsed =
        String.format(
            Locale.ROOT,
            "%02d:%02d:%02d",
            elapsedSeconds / 3_600,
            elapsedSeconds / 60 % 60,
            elapsedSeconds % 60,
        )
    Surface(
        color = MaterialTheme.colorScheme.surfaceContainerHigh,
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 14.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Box(modifier = Modifier.size(7.dp).background(MaterialTheme.colorScheme.error, CircleShape))
            Text(
                text = "${stringResource(R.string.mirror_broadcasting)} · $elapsed",
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodyMedium,
            )
        }
    }
}

@Composable
private fun MirrorActionButton(
    stage: ScreenMirrorStage,
    lanConnected: Boolean,
    onRequestProjection: () -> Unit,
    onStop: () -> Unit,
) {
    val isActive = stage == ScreenMirrorStage.STREAMING || stage == ScreenMirrorStage.CONNECTING
    SkeinLinkButton(
        onClick = if (isActive) onStop else onRequestProjection,
        enabled = stage != ScreenMirrorStage.CONNECTING && (isActive || lanConnected),
        modifier = Modifier.fillMaxWidth(0.96f).widthIn(max = 440.dp).heightIn(min = 52.dp),
    ) {
        Text(
            text = stringResource(if (isActive) R.string.mirror_stop else R.string.mirror_start),
            fontSize = 14.sp,
            fontWeight = FontWeight.SemiBold,
            textAlign = TextAlign.Center,
        )
    }
}
