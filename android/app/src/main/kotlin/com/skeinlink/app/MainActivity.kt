package com.skeinlink.app

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.app.NotificationManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Bundle
import android.util.Log
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.width
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.core.graphics.drawable.toDrawable
import androidx.core.view.WindowCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.core.pairing.ActivePeerPlatformHolder
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.PairedDeviceStore
import com.skeinlink.core.transport.ActiveTransportHolder
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.ConnectionStateHolder
import com.skeinlink.core.transport.PeerBatteryHolder
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.carriesBulkPayload
import com.skeinlink.design.LocalSkeinLinkDarkTheme
import com.skeinlink.design.SkeinLinkAnimatedScreen
import com.skeinlink.design.SkeinLinkTheme
import com.skeinlink.features.clipboard.ClipboardCoordinator
import com.skeinlink.features.clipboard.ClipboardOutbox
import com.skeinlink.features.clipboard.ClipboardSyncEffect
import com.skeinlink.features.clipboard.ClipboardSyncSettingsStore
import com.skeinlink.features.clipboard.history.ClipboardHistoryContentType
import com.skeinlink.features.clipboard.history.ClipboardHistoryEntity
import com.skeinlink.features.clipboard.history.ClipboardHistoryRepository
import com.skeinlink.features.clipboard.history.ClipboardReplayLedger
import com.skeinlink.features.files.FileTransferManager
import com.skeinlink.features.files.openTransferLocation
import com.skeinlink.features.media.AndroidMediaDeviceController
import com.skeinlink.features.mirror.MacScreenMirrorController
import com.skeinlink.features.mirror.MirrorScreen
import com.skeinlink.features.mirror.ScreenMirrorController
import com.skeinlink.features.mirror.ScreenMirrorStage
import com.skeinlink.features.notifications.NotificationMirrorSettings
import com.skeinlink.features.notifications.NotificationMirrorSettingsStore
import com.skeinlink.features.notifications.isNotificationAccessGranted
import com.skeinlink.features.pairing.PairedDeviceDataStore
import com.skeinlink.features.pairing.PairingScreen
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

private const val TAG = "MainActivity"

private sealed interface AppState {
    data object Loading : AppState

    data object Onboarding : AppState

    data object NotPaired : AppState

    data object ChooseMac : AppState

    data class Paired(
        val device: DeviceInfo,
        val namespace: String?,
    ) : AppState
}

private val AppState.navigationIndex: Int
    get() =
        when (this) {
            AppState.Loading -> 0
            AppState.Onboarding -> 1
            AppState.NotPaired -> 2
            AppState.ChooseMac -> 3
            is AppState.Paired -> 3
        }

private enum class HomeDestination {
    DASHBOARD,
    MIRROR,
    ACCESSIBILITY,
}

@Composable
private fun SyncSystemBarsWithTheme() {
    val dark = LocalSkeinLinkDarkTheme.current
    val background = MaterialTheme.colorScheme.background
    val view = LocalView.current
    LaunchedEffect(dark, background) {
        val window = (view.context as Activity).window
        window.setBackgroundDrawable(background.toArgb().toDrawable())
        WindowCompat.getInsetsController(window, view).apply {
            isAppearanceLightStatusBars = !dark
            isAppearanceLightNavigationBars = !dark
        }
    }
}

private data class HomeOpenRequest(
    val token: Long,
    val permissions: Boolean,
)

class MainActivity : ComponentActivity() {
    private val openHomeRequest = MutableStateFlow<HomeOpenRequest?>(null)
    private val openMirrorRequest = MutableStateFlow<MirrorOpenRequest?>(null)

    override fun attachBaseContext(newBase: Context) {
        super.attachBaseContext(newBase.withAppLanguage())
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        recordOpenHomeRequest(intent)
        val store = PairedDeviceDataStore(applicationContext)

        ThemeStore.load(applicationContext)
        AppUpdateStore.shared.checkOnLaunch()

        setContent {
            val themeChoice by ThemeStore.choice.collectAsStateWithLifecycle()
            SkeinLinkTheme(themeChoice) {
                SyncSystemBarsWithTheme()
                val request by openHomeRequest.collectAsStateWithLifecycle()
                val mirrorRequest by openMirrorRequest.collectAsStateWithLifecycle()
                SkeinLinkApp(store, request, mirrorRequest)
            }
        }
    }

    override fun onStart() {
        super.onStart()
        ConnectionReconnectRequests.request()
    }

    override fun onNewIntent(intent: android.content.Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        recordOpenHomeRequest(intent)
        ConnectionReconnectRequests.request()
    }

    private fun recordOpenHomeRequest(intent: android.content.Intent?) {
        when (intent?.action) {
            ACTION_OPEN_HOME, ACTION_OPEN_PERMISSIONS -> {
                if (intent.action == ACTION_OPEN_PERMISSIONS) {
                    getSystemService(NotificationManager::class.java).cancel(PERMISSIONS_REQUEST_NOTIFICATION_ID)
                }
                openMirrorRequest.value = null
                openHomeRequest.value = HomeOpenRequest(System.nanoTime(), intent.action == ACTION_OPEN_PERMISSIONS)
                intent.action = null
            }
            ACTION_OPEN_MIRROR -> {
                openHomeRequest.value = null
                openMirrorRequest.value =
                    MirrorOpenRequest(
                        token = System.nanoTime(),
                        direction = intent.getStringExtra(EXTRA_MIRROR_DIRECTION) ?: "android_to_mac",
                    )
            }
        }
    }

    companion object {
        internal const val ACTION_OPEN_PERMISSIONS = "com.skeinlink.app.action.OPEN_PERMISSIONS"
        internal const val ACTION_OPEN_HOME = "com.skeinlink.app.action.OPEN_HOME"
        internal const val ACTION_OPEN_MIRROR = "com.skeinlink.app.action.OPEN_MIRROR"
        internal const val EXTRA_MIRROR_DIRECTION = "com.skeinlink.app.extra.MIRROR_DIRECTION"
    }
}

private data class MirrorOpenRequest(
    val token: Long,
    val direction: String,
)

@Composable
private fun SkeinLinkApp(
    store: PairedDeviceDataStore,
    openHomeRequest: HomeOpenRequest?,
    openMirrorRequest: MirrorOpenRequest?,
) {
    var appState by remember { mutableStateOf<AppState>(AppState.Loading) }
    var onboardingEligible by rememberSaveable { mutableStateOf(true) }
    val scope = rememberCoroutineScope()
    val activity = LocalActivity.current
    val context = LocalContext.current

    suspend fun refresh() {
        val registry = store.registry.first()
        val mac = registry.activeMac
        ActivePeerPlatformHolder.set(mac?.device)
        appState =
            when {
                mac != null -> {
                    onboardingEligible = false
                    AppState.Paired(mac.device, mac.dataNamespace())
                }
                registry.macs.isNotEmpty() -> AppState.ChooseMac
                onboardingEligible && !OnboardingStore.isCompleted(context) -> AppState.Onboarding
                else -> AppState.NotPaired
            }
    }

    LaunchedEffect(Unit) {
        refresh()
        PairingResetEvents.events.collect { refresh() }
    }

    SkeinLinkAnimatedScreen(
        targetState = appState,
        isForward = { initial, target -> target.navigationIndex >= initial.navigationIndex },
        modifier = Modifier.fillMaxSize().homeNavigationInsets(appState is AppState.Paired),
        contentKey = { it::class },
    ) { state ->
        when (state) {
            AppState.Loading -> LoadingScreen()
            AppState.Onboarding ->
                OnboardingScreen(
                    onPairAMac = {
                        if (!OnboardingStore.markCompleted(context)) {
                            Log.e(TAG, "Failed to persist onboarding completion")
                        }
                        onboardingEligible = false
                        appState = AppState.NotPaired
                    },
                )
            AppState.NotPaired ->
                PairingScreen(
                    store = store,
                    onBack = { activity?.finish() },
                    onPaired = {
                        scope.launch {
                            ClipboardReplayLedger.getInstance(context).clear()
                            ClipboardOutbox.getInstance(context).startNewSession()
                            AccessibilityPromptStore.reset(context)
                            refresh()
                        }
                    },
                )
            AppState.ChooseMac -> ChooseSavedMacScreen()
            is AppState.Paired ->
                HomeScreen(
                    device = state.device,
                    namespace = state.namespace,
                    openHomeRequest = openHomeRequest,
                    openMirrorRequest = openMirrorRequest,
                    onUnpair = {
                        scope.launchClearPairingState(context, store) {
                            onboardingEligible = false
                            appState = AppState.NotPaired
                        }
                    },
                )
        }
    }
    AppUpdateDialog()
}

private fun CoroutineScope.launchClearPairingState(
    context: Context,
    store: PairedDeviceStore,
    onDeviceCleared: () -> Unit,
) = launch {
    try {
        clearPairingState(
            context = context,
            store = store,
            notifyPeer = true,
            onDeviceCleared = onDeviceCleared,
        )
    } catch (e: CancellationException) {
        throw e
    } catch (
        @Suppress("TooGenericExceptionCaught") e: Exception,
    ) {
        Log.e(TAG, "Could not clear paired device", e)
    }
}

@Composable
private fun LoadingScreen() {
    Surface(modifier = Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            CircularProgressIndicator()
        }
    }
}

@Composable
@Suppress(
    "CyclomaticComplexMethod",
    "LongMethod",
)
private fun HomeScreen(
    device: DeviceInfo,
    namespace: String?,
    openHomeRequest: HomeOpenRequest?,
    openMirrorRequest: MirrorOpenRequest?,
    onUnpair: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var destination by rememberSaveable { mutableStateOf(HomeDestination.DASHBOARD) }
    var homeTab by rememberSaveable {
        mutableStateOf(HomeTab.HOME)
    }
    var mirrorInitialDirection by rememberSaveable { mutableStateOf<String?>(null) }
    var settingsTarget by remember { mutableStateOf<SettingsSectionTarget?>(null) }
    var settingsOpen by rememberSaveable { mutableStateOf(false) }
    var settingsSheetPage by rememberSaveable { mutableStateOf(SettingsPage.OVERVIEW) }
    var settingsNotificationsOpen by rememberSaveable { mutableStateOf(false) }
    var macListRequest by rememberSaveable { mutableStateOf(0) }
    val openNotificationSettings: () -> Unit = {
        settingsTarget = null
        settingsSheetPage = SettingsPage.SYNCHRONIZATION
        settingsNotificationsOpen = true
        settingsOpen = true
        destination = HomeDestination.DASHBOARD
    }
    val fileTransferManager = remember { FileTransferManager.getInstance(context) }
    val transfers by fileTransferManager.items.collectAsStateWithLifecycle()
    val mirrorState by ScreenMirrorController.state.collectAsStateWithLifecycle()
    val macMirrorState by MacScreenMirrorController.state.collectAsStateWithLifecycle()
    val mediaDeviceState by AndroidMediaDeviceController.state.collectAsStateWithLifecycle()
    val microphonePermission =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
            if (granted) AndroidMediaDeviceController.setMicrophoneEnabled(context, device, true)
        }
    val filePicker =
        rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
            uris.forEach { uri ->
                runCatching {
                    context.contentResolver.takePersistableUriPermission(
                        uri,
                        Intent.FLAG_GRANT_READ_URI_PERMISSION,
                    )
                }
            }
            if (uris.isNotEmpty()) fileTransferManager.upload(uris, device)
        }
    val projectionManager = remember { context.getSystemService(MediaProjectionManager::class.java) }
    val projectionPermission =
        rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
            val data = result.data
            if (result.resultCode == Activity.RESULT_OK && data != null) {
                scope.launch {
                    val currentDevice =
                        try {
                            PairedDeviceDataStore(context.applicationContext).load() ?: device
                        } catch (
                            @Suppress("TooGenericExceptionCaught") e: Exception,
                        ) {
                            Log.w(TAG, "Could not refresh the mirror endpoint", e)
                            device
                        }
                    ScreenMirrorController.start(context, result.resultCode, data, currentDevice)
                }
            }
        }
    val accessibilityGate = rememberHomeAccessibilityGate(context)
    LaunchedEffect(openHomeRequest) {
        if (openHomeRequest != null) {
            if (openHomeRequest.permissions) {
                settingsTarget = null
                settingsSheetPage = SettingsPage.PERMISSIONS
                settingsNotificationsOpen = false
                settingsOpen = true
            }
            accessibilityGate.dismiss()
            destination = HomeDestination.DASHBOARD
        }
    }
    LaunchedEffect(openMirrorRequest) {
        if (openMirrorRequest != null) {
            accessibilityGate.dismiss()
            mirrorInitialDirection = openMirrorRequest.direction
            destination = HomeDestination.MIRROR
        }
    }
    val visibleDestination =
        if (!accessibilityGate.enabled && accessibilityGate.promptVisible) {
            HomeDestination.ACCESSIBILITY
        } else {
            destination
        }
    BackHandler(enabled = visibleDestination != HomeDestination.DASHBOARD) {
        if (visibleDestination == HomeDestination.ACCESSIBILITY) {
            accessibilityGate.dismiss()
        } else {
            destination = HomeDestination.DASHBOARD
        }
    }
    ConnectionServiceEffect(device)
    val data = rememberHomeScreenData(context, namespace)
    val microphoneTransportAvailable =
        data.connectionState == ConnectionState.CONNECTED && data.activeTransport?.carriesBulkPayload == true
    val microphoneStatus =
        peerAwareString(
            when {
                !microphoneTransportAvailable -> R.string.home_media_lan_required
                mediaDeviceState.microphoneStreaming -> R.string.home_media_streaming
                mediaDeviceState.microphoneEnabled -> R.string.home_media_connecting
                else -> R.string.home_media_off
            },
        )
    val sections =
        rememberHomeSections(
            onSendFilesClick = {
                homeTab = HomeTab.FILES
                destination = HomeDestination.DASHBOARD
            },
            onMirrorScreenClick = {
                mirrorInitialDirection = null
                destination = HomeDestination.MIRROR
            },
            mirrorActive =
                mirrorState.stage == ScreenMirrorStage.STREAMING ||
                    macMirrorState.stage == ScreenMirrorStage.STREAMING,
            clipboardSyncEnabled = data.clipboardSyncEnabled,
            onClipboardSyncToggle = {
                scope.launch { data.clipboardSyncSettings.setEnabled(!data.clipboardSyncEnabled) }
            },
            notificationsEnabled = data.notificationsEnabled,
            notificationAccessGranted = data.notificationAccessGranted,
            onNotificationsClick = openNotificationSettings,
            calendarSyncEnabled = data.calendarSyncEnabled,
            onCalendarClick = {
                settingsTarget = SettingsSectionTarget.CALENDAR
                settingsSheetPage = settingsTarget.settingsPage()
                settingsNotificationsOpen = false
                settingsOpen = true
                destination = HomeDestination.DASHBOARD
            },
            microphoneEnabled = mediaDeviceState.microphoneEnabled,
            microphoneStatus = microphoneStatus,
            onMicrophoneToggle = {
                if (mediaDeviceState.microphoneEnabled) {
                    AndroidMediaDeviceController.setMicrophoneEnabled(context, device, false)
                } else if (microphoneTransportAvailable) {
                    if (
                        ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) ==
                        PackageManager.PERMISSION_GRANTED
                    ) {
                        AndroidMediaDeviceController.setMicrophoneEnabled(context, device, true)
                    } else {
                        microphonePermission.launch(Manifest.permission.RECORD_AUDIO)
                    }
                }
            },
        )
    val hotspotHintDismissed by TransportPriorityStore.hotspotHintDismissed.collectAsStateWithLifecycle()
    val hotspotStatus by HotspotStateHolder.status.collectAsStateWithLifecycle()
    val startHotspot = rememberHotspotStarter()
    var showHotspotDismissNotice by rememberSaveable { mutableStateOf(false) }
    if (showHotspotDismissNotice) {
        AlertDialog(
            onDismissRequest = { showHotspotDismissNotice = false },
            modifier = Modifier.width(300.dp),
            title = {
                Text(
                    text = stringResource(R.string.hotspot_dismiss_title),
                    modifier = Modifier.fillMaxWidth(),
                    textAlign = TextAlign.Center,
                )
            },
            text = {
                Text(
                    text = stringResource(R.string.hotspot_dismiss_body),
                    modifier = Modifier.fillMaxWidth(),
                    textAlign = TextAlign.Center,
                )
            },
            confirmButton = {
                Button(
                    onClick = {
                        showHotspotDismissNotice = false
                        TransportPriorityStore.dismissHotspotHint()
                    },
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Text(stringResource(R.string.hotspot_dismiss_confirm))
                }
            },
        )
    }

    SkeinLinkAnimatedScreen(
        targetState = visibleDestination,
        isForward = { initial, target -> target.ordinal >= initial.ordinal },
        modifier = Modifier.fillMaxSize(),
    ) { screen ->
        when (screen) {
            HomeDestination.DASHBOARD ->
                HomeDashboard(
                    deviceName = device.name,
                    connectionState = data.connectionState,
                    activeTransport = data.activeTransport,
                    batteryLevel = data.peerBatteryLevel,
                    batteryCharging = data.peerBatteryCharging,
                    sections = sections,
                    actions =
                        HomeNavigationActions(
                            chooseFiles = { filePicker.launch(arrayOf("*/*")) },
                            openFiles = {
                                homeTab = HomeTab.FILES
                                destination = HomeDestination.DASHBOARD
                            },
                            openMirror = {
                                mirrorInitialDirection = null
                                destination = HomeDestination.MIRROR
                            },
                            toggleNotifications = {
                                scope.launch {
                                    NotificationMirrorSettingsStore
                                        .getInstance(context)
                                        .setEnabled(!data.notificationsEnabled)
                                }
                            },
                            stopMirror = {
                                if (mirrorState.stage ==
                                    ScreenMirrorStage.STREAMING
                                ) {
                                    ScreenMirrorController.stop(context)
                                }
                                if (macMirrorState.stage == ScreenMirrorStage.STREAMING) {
                                    MirrorControlEvents.requestStop("mac_to_android")
                                    MacScreenMirrorController.stop(context)
                                }
                            },
                        ),
                    transfers = transfers,
                    onCancelTransfer = fileTransferManager::cancel,
                    tab = homeTab,
                    onTabSelected = { homeTab = it },
                    fileActions =
                        HomeFileActions(
                            open = { openTransferLocation(context, it) },
                            pause = fileTransferManager::pause,
                            resume = fileTransferManager::resume,
                            cancel = fileTransferManager::cancel,
                            clear = {
                                HomeFilePreviewLoader.clear()
                                fileTransferManager.clearFinishedHistory()
                            },
                        ),
                    accessibilityGate = accessibilityGate,
                    historyEntries = data.historyEntries,
                    onSettingsClick = {
                        settingsTarget = null
                        settingsSheetPage = SettingsPage.OVERVIEW
                        settingsNotificationsOpen = false
                        settingsOpen = true
                    },
                    settingsOpen = settingsOpen,
                    macListRequest = macListRequest,
                    settingsContent = {
                        HomeSettingsSheet(
                            device = device,
                            page = settingsSheetPage,
                            onPage = { settingsSheetPage = it },
                            initialNotificationsOpen = settingsNotificationsOpen,
                            initialTarget = settingsTarget,
                            onDismiss = { settingsOpen = false },
                            onUnpair = {
                                scope.launch {
                                    val registry = PairedDeviceDataStore(context).registry.first()
                                    if (registry.macs.size > 1) {
                                        settingsOpen = false
                                        macListRequest++
                                    } else {
                                        onUnpair()
                                    }
                                }
                            },
                        )
                    },
                    showHotspotHint =
                        shouldShowHotspotHint(
                            activeTransport = data.activeTransport,
                            status = hotspotStatus,
                            isDismissed = hotspotHintDismissed,
                        ),
                    onTurnOnHotspot = startHotspot,
                    onDismissHotspotHint = { showHotspotDismissNotice = true },
                    onClearHistory = {
                        scope.launch { data.historyRepository.clearUnpinned() }
                    },
                    onPinHistoryEntry = { entry ->
                        scope.launch { data.historyRepository.setPinned(entry.id, !entry.isPinned) }
                    },
                    onHistoryEntryTapped = { entry ->
                        when (entry.contentType) {
                            ClipboardHistoryContentType.TEXT ->
                                data.clipboardCoordinator.copyToClipboard(entry.text)
                            ClipboardHistoryContentType.IMAGE ->
                                scope.launch {
                                    data.historyRepository.readImage(entry)?.let { image ->
                                        data.clipboardCoordinator.copyImageToClipboard(
                                            image.data,
                                            image.mimeType,
                                        )
                                    }
                                }
                        }
                    },
                )
            HomeDestination.MIRROR ->
                MirrorScreen(
                    deviceName = device.name,
                    lanConnected =
                        data.connectionState == ConnectionState.CONNECTED &&
                            data.activeTransport?.carriesBulkPayload == true,
                    transportLabel = data.activeTransport.transportLabel(),
                    initialSource = mirrorInitialDirection,
                    onRequestProjection = {
                        projectionPermission.launch(projectionManager.createScreenCaptureIntent())
                    },
                    onStop = { ScreenMirrorController.stop(context) },
                    onRequestMacStream = {
                        MirrorControlEvents.requestMacScreen()
                    },
                    onStopMacStream = {
                        MirrorControlEvents.requestStop("mac_to_android")
                        MacScreenMirrorController.stop(context)
                    },
                    onBack = {
                        mirrorInitialDirection = null
                        destination = HomeDestination.DASHBOARD
                    },
                )
            HomeDestination.ACCESSIBILITY -> AccessibilityPromptScreen(accessibilityGate)
        }
    }
}

internal class HomeScreenData(
    val clipboardCoordinator: ClipboardCoordinator,
    val historyRepository: ClipboardHistoryRepository,
    val historyEntries: List<ClipboardHistoryEntity>,
    val connectionState: ConnectionState,
    val activeTransport: TransportKind?,
    val peerBatteryLevel: Int?,
    val peerBatteryCharging: Boolean?,
    val clipboardSyncSettings: ClipboardSyncSettingsStore,
    val clipboardSyncEnabled: Boolean,
    val notificationsEnabled: Boolean,
    val notificationAccessGranted: Boolean,
    val calendarSyncEnabled: Boolean,
)

@Composable
internal fun rememberHomeScreenData(
    context: Context,
    namespace: String? = null,
): HomeScreenData {
    val clipboardCoordinator = remember { ClipboardCoordinator.getInstance(context) }
    val clipboardOutbox = remember { ClipboardOutbox.getInstance(context) }
    ClipboardSyncEffect(clipboardCoordinator, clipboardOutbox::offer)

    val historyRepository = remember(namespace) { ClipboardHistoryRepository.getInstance(context, namespace) }
    val historyEntries =
        androidx.compose.runtime.key(namespace) {
            historyRepository.history.collectAsStateWithLifecycle(initialValue = emptyList()).value
        }
    val connectionState by ConnectionStateHolder.current.collectAsStateWithLifecycle()
    val activeTransport by ActiveTransportHolder.current.collectAsStateWithLifecycle()
    val peerBatteryLevel by PeerBatteryHolder.current.collectAsStateWithLifecycle()
    val peerBatteryCharging by PeerBatteryHolder.charging.collectAsStateWithLifecycle()

    val clipboardSyncSettings = remember { ClipboardSyncSettingsStore.getInstance(context) }
    val clipboardSyncEnabled by clipboardSyncSettings.enabled.collectAsStateWithLifecycle(initialValue = true)
    val notificationSettingsStore = remember { NotificationMirrorSettingsStore.getInstance(context) }
    val notificationsEnabled by notificationSettingsStore.settings
        .collectAsStateWithLifecycle(initialValue = NotificationMirrorSettings())
    val calendarSyncSettings = remember { CalendarSyncSettingsStore.getInstance(context) }
    val calendarSyncEnabled by calendarSyncSettings.enabled.collectAsStateWithLifecycle()
    val lifecycleOwner = LocalLifecycleOwner.current
    var notificationAccessGranted by remember { mutableStateOf(isNotificationAccessGranted(context)) }
    DisposableEffect(lifecycleOwner, context) {
        val observer =
            LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_RESUME) {
                    notificationAccessGranted = isNotificationAccessGranted(context)
                }
            }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    return HomeScreenData(
        clipboardCoordinator = clipboardCoordinator,
        historyRepository = historyRepository,
        historyEntries = historyEntries,
        connectionState = connectionState,
        activeTransport = activeTransport?.kind,
        peerBatteryLevel = peerBatteryLevel,
        peerBatteryCharging = peerBatteryCharging,
        clipboardSyncSettings = clipboardSyncSettings,
        clipboardSyncEnabled = clipboardSyncEnabled,
        notificationsEnabled = notificationsEnabled.enabled,
        notificationAccessGranted = notificationAccessGranted,
        calendarSyncEnabled = calendarSyncEnabled,
    )
}

@Composable
@SuppressLint("InlinedApi")
private fun ConnectionServiceEffect(device: DeviceInfo) {
    val context = LocalContext.current
    val connectionPermissionLauncher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
            ConnectionService.start(context, device.name)
        }
    LaunchedEffect(device) {
        val permissions =
            buildList {
                add(Manifest.permission.BLUETOOTH_ADVERTISE)
                add(Manifest.permission.BLUETOOTH_CONNECT)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    add(Manifest.permission.NEARBY_WIFI_DEVICES)
                    add(Manifest.permission.POST_NOTIFICATIONS)
                }
            }
        if (permissions.all { permission ->
                ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED
            }
        ) {
            ConnectionService.start(context, device.name)
        } else {
            connectionPermissionLauncher.launch(permissions.toTypedArray())
        }
    }
}
