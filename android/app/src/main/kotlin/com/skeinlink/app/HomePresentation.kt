package com.skeinlink.app

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.interaction.collectIsHoveredAsState
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.disabled
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.kyant.backdrop.backdrops.layerBackdrop
import com.kyant.backdrop.backdrops.rememberLayerBackdrop
import com.skeinlink.design.BrandMark
import kotlinx.coroutines.launch

internal val HomeEasing = CubicBezierEasing(0.2f, 0.8f, 0.2f, 1f)

internal enum class HomePanel {
    DEVICE,
    TOOLS,
    SYNC,
    SYNC_SETTINGS,
    NOTIFICATIONS,
    SEND,
    MIC,
    CONNECTION,
    CONNECTED_MACS,
    CONTROL,
}

internal enum class HomeTab(
    val title: Int,
    val icon: ImageVector,
) {
    HOME(R.string.home_nav_home, HomeIcons.Home),
    CLIPBOARD(R.string.home_nav_clipboard, HomeIcons.Clipboard),
    FILES(R.string.home_nav_files, HomeIcons.Folder),
    MORE(R.string.home_nav_more, HomeIcons.More),
}

internal class HomeNavigationActions(
    val chooseFiles: () -> Unit,
    val openFiles: () -> Unit,
    val openMirror: () -> Unit,
    val toggleNotifications: () -> Unit,
    val stopMirror: () -> Unit,
)

@Composable
internal fun HomeDashboardFrame(
    selected: HomeTab,
    blurred: Boolean,
    onSelect: (HomeTab) -> Unit,
    onSettings: () -> Unit,
    content: @Composable (HomeTab, Dp) -> Unit,
) {
    val blur by animateDpAsState(
        if (blurred) 12.dp else 0.dp,
        tween(240, easing = HomeEasing),
        label = "home-backdrop-blur",
    )
    val systemBottom = WindowInsets.navigationBars.asPaddingValues().calculateBottomPadding()
    val contentBottom = 88.dp + systemBottom
    val backdrop = rememberLayerBackdrop()
    Box(
        modifier =
            Modifier
                .fillMaxSize()
                .blur(blur)
                .dismissClipboardSearchOnBlankTap(selected),
    ) {
        Box(
            Modifier
                .fillMaxSize()
                .layerBackdrop(backdrop),
        ) {
            HomeBackdrop(Modifier.matchParentSize())
            Column(
                Modifier
                    .fillMaxSize()
                    .statusBarsPadding()
                    .imePadding(),
            ) {
                HomeBrandHeader(onSettings)
                androidx.compose.animation.Crossfade(
                    targetState = selected,
                    animationSpec = tween(200, easing = HomeEasing),
                    modifier = Modifier.weight(1f),
                    label = "home-tab",
                ) { tab ->
                    HomeTabViewport(tab, contentBottom, content)
                }
            }
            Box(
                Modifier
                    .align(Alignment.BottomCenter)
                    .imePadding()
                    .fillMaxWidth()
                    .height(contentBottom + 22.dp)
                    .homeNavigationFade(),
            )
        }
        Box(
            Modifier.align(Alignment.BottomCenter).navigationBarsPadding().imePadding(),
        ) {
            HomeBottomNavigation(selected, onSelect, backdrop = backdrop)
        }
    }
}

@Composable
private fun HomeTabViewport(
    tab: HomeTab,
    bottomInset: Dp,
    content: @Composable (HomeTab, Dp) -> Unit,
) {
    val scroll = rememberScrollState()
    Column(
        Modifier
            .fillMaxSize()
            .then(
                if (tab == HomeTab.CLIPBOARD ||
                    tab == HomeTab.FILES
                ) {
                    Modifier
                } else {
                    Modifier.verticalScroll(scroll)
                },
            ).padding(start = 20.dp, end = 20.dp, top = 12.dp)
            .then(
                if (tab == HomeTab.CLIPBOARD ||
                    tab == HomeTab.FILES
                ) {
                    Modifier
                } else {
                    Modifier.padding(bottom = bottomInset)
                },
            ),
    ) { content(tab, bottomInset) }
}

@Composable
private fun Modifier.dismissClipboardSearchOnBlankTap(selected: HomeTab): Modifier =
    if (selected == HomeTab.CLIPBOARD) dismissKeyboardOnBlankTap() else this

@Composable
private fun Modifier.dismissKeyboardOnBlankTap(): Modifier {
    val focusManager = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    return pointerInput(focusManager, keyboard) {
        detectTapGestures {
            focusManager.clearFocus()
            keyboard?.hide()
        }
    }
}

@Composable
private fun HomeBrandHeader(onSettings: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().height(68.dp).padding(horizontal = 20.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            BrandMark(size = 29.dp)
            Text("Skein Link", style = MaterialTheme.typography.titleMedium)
        }
        HomeSurface(Modifier.size(48.dp), radius = 16, onClick = onSettings) {
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Icon(
                    HomeIcons.Settings,
                    stringResource(R.string.nav_settings),
                    modifier = Modifier.size(22.dp),
                )
            }
        }
    }
}

@Composable
internal fun HomeSurface(
    modifier: Modifier = Modifier,
    radius: Int = 18,
    selected: Boolean = false,
    bordered: Boolean = true,
    transparent: Boolean = false,
    fill: Color? = null,
    onClick: (() -> Unit)? = null,
    contentAlignment: Alignment = Alignment.TopStart,
    content: @Composable () -> Unit,
) {
    val interactions = remember { MutableInteractionSource() }
    val pressed by interactions.collectIsPressedAsState()
    val hovered by interactions.collectIsHoveredAsState()
    val focused by interactions.collectIsFocusedAsState()
    val colors = MaterialTheme.colorScheme
    val layer by animateColorAsState(
        targetValue =
            colors.onSurface.copy(
                alpha =
                    if (pressed) {
                        0.09f
                    } else if (hovered) {
                        0.05f
                    } else {
                        0f
                    },
            ),
        animationSpec = tween(240, easing = HomeEasing),
        label = "home-state-layer",
    )
    val shape = RoundedCornerShape(radius.dp)
    Box(
        modifier =
            modifier
                .clip(shape)
                .background(
                    fill ?: when {
                        selected -> colors.onSurface.copy(alpha = if (homePalette().dark) 0.08f else 0.05f)
                        transparent -> Color.Transparent
                        else -> colors.surfaceContainer
                    },
                ).then(
                    if (focused || bordered) {
                        Modifier.border(
                            BorderStroke(
                                if (focused) 2.dp else 1.dp,
                                if (focused) colors.primary else colors.outlineVariant,
                            ),
                            shape,
                        )
                    } else {
                        Modifier
                    },
                ).then(
                    if (onClick == null) {
                        Modifier
                    } else {
                        Modifier.clickable(interactions, indication = null, role = Role.Button, onClick = onClick)
                    },
                ),
        contentAlignment = contentAlignment,
    ) {
        Box(Modifier.matchParentSize().background(layer))
        content()
    }
}

@Composable
internal fun HomeIconButton(
    icon: ImageVector,
    description: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    HomeSurface(modifier.size(48.dp), radius = 24, bordered = false, transparent = true, onClick = onClick) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            Icon(icon, description, modifier = Modifier.size(22.dp))
        }
    }
}

@Composable
internal fun HomePrimaryButton(
    label: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
) {
    HomeSurface(
        modifier.heightIn(min = 48.dp).alpha(if (enabled) 1f else 0.4f).semantics { if (!enabled) disabled() },
        radius = 14,
        fill = homePalette().actionFill,
        bordered = false,
        onClick = if (enabled) onClick else null,
    ) {
        Box(
            Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 14.dp),
            contentAlignment = Alignment.Center,
        ) {
            Text(
                label,
                color = homePalette().actionLabel,
                fontSize = 13.sp,
                lineHeight = 18.sp,
                fontWeight = FontWeight.Medium,
            )
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun HomeBottomSheet(
    title: String,
    onDismiss: () -> Unit,
    titleMaxLines: Int = Int.MAX_VALUE,
    content: @Composable () -> Unit,
) {
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    val scope = rememberCoroutineScope()
    var closing by remember { mutableStateOf(false) }
    val closePanel: () -> Unit = {
        if (!closing) {
            closing = true
            scope.launch {
                sheetState.hide()
                onDismiss()
            }
        }
    }
    val drag = rememberHomeSheetDrag(enabled = !closing, onClose = closePanel)
    val shape = homeSheetShape()
    ModalBottomSheet(
        modifier = drag.sheet,
        sheetGesturesEnabled = false,
        onDismissRequest = onDismiss,
        sheetState = sheetState,
        shape = shape,
        containerColor = Color.Transparent,
        contentColor = MaterialTheme.colorScheme.onSurface,
        scrimColor =
            if (homePalette().dark) {
                homePalette().top.copy(
                    alpha = 0.43f,
                )
            } else {
                homePalette().ink.copy(alpha = 0.15f)
            },
        tonalElevation = 0.dp,
        dragHandle = null,
        contentWindowInsets = { WindowInsets.statusBars },
        properties =
            ModalBottomSheetProperties(
                isAppearanceLightStatusBars = !homePalette().dark,
                isAppearanceLightNavigationBars = !homePalette().dark,
            ),
    ) {
        HomeSheetSystemBars()
        Column(
            Modifier
                .fillMaxWidth()
                .clip(shape)
                .background(homePalette().sheet)
                .then(if (homePalette().dark) Modifier else Modifier.border(1.dp, homePalette().glassBorder, shape))
                .navigationBarsPadding()
                .dismissKeyboardOnBlankTap(),
        ) {
            HomeSheetHeader(title, drag.header, titleMaxLines, closePanel)
            content()
        }
    }
}
