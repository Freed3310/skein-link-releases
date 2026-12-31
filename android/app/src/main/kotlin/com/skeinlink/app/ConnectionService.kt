package com.skeinlink.app

import android.Manifest
import android.app.NotificationManager
import android.app.Service
import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.media.AudioManager
import android.net.Uri
import android.os.BatteryManager
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.util.Log
import android.widget.Toast
import androidx.compose.runtime.getValue
import androidx.core.content.ContextCompat
import androidx.core.content.IntentCompat
import com.skeinlink.core.pairing.ActivePeerPlatformHolder
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.pairing.LanPeerActivation
import com.skeinlink.core.pairing.PairingPayload
import com.skeinlink.core.pairing.PairingRegistry
import com.skeinlink.core.pairing.SavedMac
import com.skeinlink.core.pairing.hexBleKeyToBytes
import com.skeinlink.core.pairing.pairingBleDiscoveryUuid
import com.skeinlink.core.pairing.resolvedDesktopType
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.protocol.UnsupportedMessageEnvelopeVersion
import com.skeinlink.core.transport.ActiveTransportHolder
import com.skeinlink.core.transport.CableEndpoints
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.ConnectionStateHolder
import com.skeinlink.core.transport.DataPlaneEndpoints
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.PeerBatteryHolder
import com.skeinlink.core.transport.Transport
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.TransportRouter
import com.skeinlink.features.clipboard.ClipboardContent
import com.skeinlink.features.clipboard.ClipboardCoordinator
import com.skeinlink.features.clipboard.ClipboardOutbox
import com.skeinlink.features.clipboard.ClipboardOutboxEvent
import com.skeinlink.features.clipboard.ClipboardSyncSettingsStore
import com.skeinlink.features.clipboard.history.ClipboardHistoryRepository
import com.skeinlink.features.clipboard.history.ClipboardReplayLedger
import com.skeinlink.features.control.MacRemoteControlEvents
import com.skeinlink.features.control.RemoteControlDispatcher
import com.skeinlink.features.files.FileTransferManager
import com.skeinlink.features.files.FileTransferState
import com.skeinlink.features.files.SyncFolderManager
import com.skeinlink.features.media.AndroidMediaDeviceController
import com.skeinlink.features.mirror.MacScreenMirrorController
import com.skeinlink.features.mirror.ScreenMirrorController
import com.skeinlink.features.mirror.ScreenMirrorStage
import com.skeinlink.features.notifications.MusicSessionBridge
import com.skeinlink.features.notifications.NotificationMirrorSettingsStore
import com.skeinlink.features.notifications.NotificationOutbox
import com.skeinlink.features.notifications.OneTimeCodeOutbox
import com.skeinlink.features.pairing.LocalDeviceIdentity
import com.skeinlink.features.pairing.PairedDeviceDataStore
import com.skeinlink.features.pairing.updateDeviceType
import com.skeinlink.identity.BlePeerIdentity
import com.skeinlink.transportble.BleTransport
import com.skeinlink.transportcloud.CloudRelayEndpoint
import com.skeinlink.transportcloud.CloudTransport
import com.skeinlink.transportlan.LanTransport
import com.skeinlink.transportlan.revokeSavedMacOverLan
import com.skeinlink.transportusb.UsbAccessoryTransport
import com.skeinlink.transportusb.UsbPortForward
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.merge
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.SerializationException
import java.io.IOException
import java.util.UUID

private const val TAG = "ConnectionService"

private const val NOTIFICATION_DEVICE_PREFS = "connection_notification"
private const val NOTIFICATION_DEVICE_NAME_KEY = "paired_device_name"
private const val CONNECTION_HEARTBEAT_INTERVAL_MS = 5_000L

@Suppress("TooManyFunctions", "LargeClass")
class ConnectionService : Service() {
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private lateinit var clipboardCoordinator: ClipboardCoordinator
    private lateinit var clipboardOutbox: ClipboardOutbox
    private var stopClipboardObservation: (() -> Unit)? = null
    private lateinit var clipboardSyncSettingsStore: ClipboardSyncSettingsStore
    private lateinit var historyRepository: ClipboardHistoryRepository
    private lateinit var replayLedger: ClipboardReplayLedger
    private var clipboardNamespace: String? = null
    private var needsCoreRebuild = false
    private lateinit var localDeviceIdentity: LocalDeviceIdentity
    private lateinit var notificationSettingsStore: NotificationMirrorSettingsStore
    private lateinit var notificationOutbox: NotificationOutbox
    private lateinit var oneTimeCodeOutbox: OneTimeCodeOutbox
    private lateinit var peerSettings: PeerSettingsCoordinator
    private lateinit var macProfiles: MacSettingsProfiles
    private val sessionChanges = Mutex()
    private val hotspotSession by lazy { HotspotSession(HotspotManager(applicationContext), serviceScope) }
    private lateinit var fileTransferManager: FileTransferManager
    private lateinit var syncFolderManager: SyncFolderManager
    private lateinit var storageMessageHandler: StorageMessageHandler
    private lateinit var dataPermissionMessages: DataPermissionMessageHandler
    private lateinit var personalDataSettings: PersonalDataSettingsStore
    private lateinit var personalMessages: PersonalMessageHandler
    private lateinit var calendarSyncSettings: CalendarSyncSettingsStore
    private lateinit var calendarSnapshots: CalendarSnapshotHandler
    private lateinit var reminderSyncSettings: ReminderSyncSettingsStore
    private lateinit var reminderSnapshots: ReminderSnapshotHandler
    private lateinit var calendarMutations: CalendarMutationCoordinator
    private lateinit var coreMessages: CoreMessageHandler
    private lateinit var findPhoneController: FindPhoneController
    private lateinit var remoteScanController: RemoteScanController
    private lateinit var linkHandoffReceiver: LinkHandoffReceiver
    private lateinit var hotspotTetheringMonitor: HotspotTetheringMonitor
    private var smsStoreObserver: SmsStoreObserver? = null

    private var notificationCatalog: List<Message.NotificationAppCatalog>? = null
    private var connectJob: Job? = null
    private var bleTransport: BleTransport? = null

    @Volatile private var activeChannel: Pair<TransportRouter, Mutex>? = null

    @Volatile private var lanTransport: LanTransport? = null

    @Volatile private var usbTransport: UsbAccessoryTransport? = null

    @Volatile private var cloudTransport: CloudTransport? = null
    private var usbPortForward: UsbPortForward? = null
    private var foregroundDeviceName: String = ""
    private val phoneModeCommandGate = PhoneModeCommandGate()
    private var connectionWakeMonitor: ConnectionWakeMonitor? = null

    override fun onCreate() {
        super.onCreate()
        connectionWakeMonitor = ConnectionWakeMonitor(applicationContext, ::wakeTransports)
        serviceScope.launch {
            ConnectionReconnectRequests.signal.requests.collect { wakeTransports() }
        }
        clipboardCoordinator = ClipboardCoordinator.getInstance(applicationContext)
        clipboardOutbox = ClipboardOutbox.getInstance(applicationContext)
        stopClipboardObservation = clipboardCoordinator.observeLocalChanges(clipboardOutbox::offer)
        clipboardSyncSettingsStore = ClipboardSyncSettingsStore.getInstance(applicationContext)
        historyRepository = ClipboardHistoryRepository.getInstance(applicationContext)
        replayLedger = ClipboardReplayLedger.getInstance(applicationContext)
        localDeviceIdentity = LocalDeviceIdentity(applicationContext)
        notificationSettingsStore = NotificationMirrorSettingsStore.getInstance(applicationContext)
        notificationOutbox = NotificationOutbox.getInstance(applicationContext)
        oneTimeCodeOutbox = OneTimeCodeOutbox.getInstance(applicationContext)
        fileTransferManager = FileTransferManager.getInstance(applicationContext)
        syncFolderManager = SyncFolderManager.getInstance(applicationContext)
        storageMessageHandler = StorageMessageHandler(applicationContext, fileTransferManager, serviceScope)
        dataPermissionMessages = DataPermissionMessageHandler(applicationContext)
        personalDataSettings = PersonalDataSettingsStore.getInstance(applicationContext)
        personalMessages = PersonalMessageHandler(applicationContext, personalDataSettings)
        calendarSyncSettings = CalendarSyncSettingsStore.getInstance(applicationContext)
        reminderSyncSettings = ReminderSyncSettingsStore.getInstance(applicationContext)
        peerSettings =
            PeerSettingsCoordinator(
                applicationContext,
                historyRepository,
                clipboardSyncSettingsStore,
                notificationSettingsStore,
                calendarSyncSettings,
                reminderSyncSettings,
                localDeviceIdentity,
            )
        macProfiles = MacSettingsProfiles(applicationContext, peerSettings, personalDataSettings)
        linkHandoffReceiver = LinkHandoffReceiver(applicationContext)
        initializeCoreMessageHandling()
        hotspotTetheringMonitor = HotspotTetheringMonitor(applicationContext).also(HotspotTetheringMonitor::start)
        smsStoreObserver = registerSmsObserver()
        PersonalDataEvents.reconcileWithSystem(applicationContext)
        instance = this
    }

    private fun initializeCoreMessageHandling() {
        findPhoneController =
            FindPhoneController(
                context = applicationContext,
                scope = serviceScope,
                sendState = { state ->
                    sendOnActiveChannel(MessageCodec.encode(state), DeliveryPolicy.LIVE_EVENT)
                },
            )
        remoteScanController =
            RemoteScanController(
                context = applicationContext,
                scope = serviceScope,
                sendResult = { result ->
                    sendOnActiveChannel(MessageCodec.encode(result), DeliveryPolicy.LIVE_EVENT)
                },
                cancelDocument = { fileTransferManager.cancel(it) },
                sendDocument = { file, peer, transferId, expiresAt ->
                    val currentPeerId = PairedDeviceDataStore(applicationContext).load()?.id
                    if (currentPeerId == peer.id && System.currentTimeMillis() <= expiresAt) {
                        fileTransferManager.uploadDocument(file, peer, transferId)
                        true
                    } else {
                        false
                    }
                },
            )
        coreMessages =
            CoreMessageHandler(
                applicationContext,
                fileTransferManager,
                replayLedger,
                historyRepository,
                clipboardCoordinator,
                hotspotSession,
                showMirror = { requestId, deviceName, direction ->
                    showMirrorRequest(requestId, deviceName, direction)
                },
                applyPeerSettings = ::handleRemoteSyncSettings,
                handleFindPhone = findPhoneController::handle,
                handleRemoteScan = remoteScanController::handle,
                handleLinkHandoff = { linkHandoffReceiver.accept(it) },
                onPeerPlatformReceived = { dev, resolvedType ->
                    val store = PairedDeviceDataStore(applicationContext)
                    val current = store.registry.first()
                    val match = current.activeMac?.takeIf { it.device.id == dev.id }
                    if (match != null) {
                        store.updateDeviceType(match.device.id, match.trustRevision, resolvedType)
                    }
                },
            )
    }

    private fun registerSmsObserver(): SmsStoreObserver =
        SmsStoreObserver(Handler(Looper.getMainLooper())).also { observer ->
            try {
                contentResolver.registerContentObserver(SmsStoreObserver.uri, true, observer)
            } catch (error: SecurityException) {
                Log.w(TAG, "SMS observer unavailable until READ_SMS is granted", error)
            }
        }

    override fun onStartCommand(
        intent: Intent?,
        flags: Int,
        startId: Int,
    ): Int {
        foregroundDeviceName = notificationDeviceName(intent)
        showConnectionNotification()
        ConnectionBootState.recordStarted(applicationContext)
        if (intent?.action == ACTION_SHARE_FILES) {
            val uris = IntentCompat.getParcelableArrayListExtra(intent, EXTRA_SHARED_URIS, Uri::class.java).orEmpty()
            if (uris.isNotEmpty()) {
                serviceScope.launch {
                    PairedDeviceDataStore(applicationContext).load()?.let { device ->
                        fileTransferManager.upload(uris, device)
                    }
                }
            }
        }
        if (intent?.action == ACTION_SHARE_LINK) {
            sendSharedLink(intent)
        }
        if (intent?.action == ACTION_REPORT_HOTSPOT_SETTINGS) {
            hotspotSession.reportSettingsResult(
                requestId = "",
                error = intent.getStringExtra(EXTRA_HOTSPOT_ERROR),
            ) { frame -> sendOnActiveChannel(frame, DeliveryPolicy.LIVE_EVENT) }
        }
        if (intent?.action == ACTION_STOP_FIND_PHONE) {
            serviceScope.launch { findPhoneController.stopLocally() }
        }
        if (intent?.action == ACTION_REMOTE_SCAN_RESULT) {
            handleRemoteScanResult(intent)
        }
        serviceScope.launch {
            sessionChanges.withLock {
                val reconfigure = intent?.action == ACTION_RECONFIGURE
                if (reconfigure) {
                    try {
                        sendCurrentPeerSettings()
                    } catch (error: IOException) {
                        Log.w(TAG, "Could not send settings before reconfiguring the connection", error)
                    }
                    delay(150)
                    stopConnectionSession(releaseBle = false)
                }
                if (connectJob?.isActive != true) startConnectionSession()
            }
        }
        return START_STICKY
    }

    private fun startConnectionSession() {
        connectJob =
            serviceScope.launch {
                try {
                    connectAndSync()
                } catch (e: CancellationException) {
                    throw e
                } catch (
                    @Suppress("TooGenericExceptionCaught") e: Exception,
                ) {
                    Log.e(TAG, "Connection session stopped unexpectedly", e)
                }
            }
    }

    private suspend fun stopConnectionSession(releaseBle: Boolean) {
        val previous = connectJob
        activeChannel = null
        fileTransferManager.setOutgoingRoute(null)
        previous?.cancel()
        syncFolderManager.interruptActiveUpload()
        lanTransport?.stop()
        usbTransport?.stop()
        cloudTransport?.stop()
        if (releaseBle) {
            bleTransport?.stop()
            bleTransport = null
        }
        previous?.join()
        connectJob = null
    }

    private suspend fun changeMac(
        macId: String,
        candidate: PairingPayload?,
        expectedRevision: Long,
        confirmedOperations: Set<MacSwitchOperation>,
    ): Set<MacSwitchOperation> =
        sessionChanges.withLock {
            val store = PairedDeviceDataStore(applicationContext)
            val registry = store.registry.first()
            check(registry.selectionRevision == expectedRevision) { "Pairing selection changed" }
            if (registry.activeMacId == macId && candidate == null) return@withLock emptySet()
            val device = switchTarget(registry, macId, candidate)
            val currentId = registry.activeMacId
            val newOperations = operations(currentId)
            if (!confirmedOperations.containsAll(newOperations)) return@withLock newOperations

            if (registry.macs.size == 1 && currentId != null && registry.activeMac?.x25519PublicKey == null) {
                BlePeerIdentity.pinnedPublicKey(applicationContext)?.let {
                    store.pinPeerKey(expectedRevision, currentId, it)
                }
            }
            macProfiles.saveBeforeSelection(currentId, device.takeIf { candidate != null })
            val latest = operations(currentId)
            if (!confirmedOperations.containsAll(latest)) return@withLock latest
            if (registry.activeMac?.device?.resolvedDesktopType() == DeviceType.WINDOWS) {
                bleTransport?.notifyPeerSwitch()
            }
            stopConnectionSession(releaseBle = true)
            try {
                stopPairOperations()
                if (candidate == null) {
                    store.select(expectedRevision, macId)
                } else {
                    store.addConfirmed(expectedRevision, device, candidate.macBleStaticKey, candidate.pairingNonce)
                }
            } finally {
                startConnectionSession()
            }
            rememberSelectedName(device.name)
            PairingResetEvents.emit()
            emptySet()
        }

    private fun switchTarget(
        registry: PairingRegistry,
        macId: String,
        candidate: PairingPayload?,
    ): DeviceInfo {
        if (candidate == null) {
            return checkNotNull(registry.macs.firstOrNull { it.device.id == macId }) { "Mac is no longer saved" }.device
        }
        check(candidate.macDeviceId == macId && candidate.macBleStaticKey != null)
        check(registry.macs.none { it.device.id == macId })
        val now = System.currentTimeMillis()
        return candidate.toDeviceInfo(now, now)
    }

    private suspend fun forgetMac(
        id: String,
        expectedRevision: Long,
    ): Unit =
        sessionChanges.withLock {
            val store = PairedDeviceDataStore(applicationContext)
            val registry = store.registry.first()
            check(registry.selectionRevision == expectedRevision) { "Pairing selection changed" }
            val mac = registry.macs.firstOrNull { it.device.id == id } ?: return@withLock
            val revoked = revokeSavedMacOverLan(applicationContext, mac)
            if (registry.activeMacId == id) {
                if (!revoked) notifyPeerBeforeForgetting()
                removeActiveMac(store, registry, mac)
            } else {
                store.forget(expectedRevision, id)
                cleanupForgottenPair(mac)
            }
            if (!revoked) {
                withContext(Dispatchers.Main.immediate) {
                    Toast
                        .makeText(
                            applicationContext,
                            getString(R.string.home_connected_macs_remote_unpair_unconfirmed, mac.device.name),
                            Toast.LENGTH_LONG,
                        ).show()
                }
            }
            PairingResetEvents.emit()
        }

    private suspend fun removeActiveMac(
        store: PairedDeviceDataStore,
        registry: PairingRegistry,
        mac: SavedMac,
    ) {
        stopConnectionSession(releaseBle = true)
        try {
            stopPairOperations()
            if (registry.macs.size == 1) {
                clearPairingState(applicationContext, store, notifyPeer = false, stopConnectionService = false)
            } else {
                store
                    .forget(
                        registry.selectionRevision,
                        mac.device.id,
                    ).activeMac
                    ?.let { rememberSelectedName(it.device.name) }
            }
            cleanupForgottenPair(mac)
        } finally {
            if (store.registry.first().activeMac != null) {
                startConnectionSession()
            } else {
                ActivePeerPlatformHolder.set(null)
                stopSelf()
            }
        }
    }

    private fun rememberSelectedName(name: String) {
        foregroundDeviceName = name
        getSharedPreferences(NOTIFICATION_DEVICE_PREFS, MODE_PRIVATE)
            .edit()
            .putString(NOTIFICATION_DEVICE_NAME_KEY, name)
            .apply()
    }

    private suspend fun notifyPeerBeforeForgetting() {
        try {
            withTimeoutOrNull(2_000) { PeerUnpairChannel.notifyPeer() }
        } catch (e: IOException) {
            Log.w(TAG, "Mac could not receive unpair", e)
        }
    }

    private suspend fun cleanupForgottenPair(mac: SavedMac) {
        val namespace = mac.dataNamespace()
        fileTransferManager.discardOutgoingTransfers(mac.device.id)
        if (mac.preparationNonce == null) BlePeerIdentity.clear(applicationContext)
        ClipboardHistoryRepository.getInstance(applicationContext, namespace).clearAll()
        ClipboardReplayLedger.getInstance(applicationContext, namespace).clear()
        macProfiles.forget(mac.device.id)
    }

    private fun operations(macId: String?): Set<MacSwitchOperation> =
        buildSet {
            if (macId == null) return@buildSet
            fileTransferManager.items.value.forEach { item ->
                if ((item.peerId == macId || item.peerId == null) && item.state in RUNNING_TRANSFERS) {
                    add(MacSwitchOperation(MacSwitchOperation.Kind.FILES, item.id))
                }
            }
            val folder = syncFolderManager.status.value
            if (folder.syncing && folder.pendingChanges > 0) {
                add(MacSwitchOperation(MacSwitchOperation.Kind.FILES, "sync-folder"))
            }
            val screen = ScreenMirrorController.state.value
            val macScreen = MacScreenMirrorController.state.value
            if (screen.stage.isRunning()) {
                add(MacSwitchOperation(MacSwitchOperation.Kind.SCREEN, "android/${screen.startedAtMillis}"))
            }
            if (macScreen.requestPending || macScreen.stage.isRunning()) {
                add(MacSwitchOperation(MacSwitchOperation.Kind.SCREEN, "mac/${macScreen.startedAtMillis}"))
            }
            val media = AndroidMediaDeviceController.state.value
            if (media.microphoneEnabled) add(MacSwitchOperation(MacSwitchOperation.Kind.MEDIA, "microphone"))
            remoteScanController.pendingRequestId?.let { add(MacSwitchOperation(MacSwitchOperation.Kind.SCAN, it)) }
        }

    private suspend fun stopPairOperations() {
        fileTransferManager.interruptIncomingTransfers()
        withContext(Dispatchers.Main.immediate) {
            ScreenMirrorController.stop(applicationContext)
            MacScreenMirrorController.stop(applicationContext)
            AndroidMediaDeviceController.stop(applicationContext)
            findPhoneController.close()
            remoteScanController.close()
            needsCoreRebuild = true
        }
        PeerBatteryHolder.set(null)
        CalendarInitialSyncGate.reset()
        clipboardOutbox.clear()
    }

    private suspend fun connectAndSync() {
        val pairedDeviceStore = PairedDeviceDataStore(applicationContext)
        val registry = pairedDeviceStore.registry.first()
        val mac =
            registry.activeMac ?: run {
                ActivePeerPlatformHolder.set(null)
                return
            }
        val device = mac.device
        ActivePeerPlatformHolder.set(device)
        val namespace = mac.dataNamespace()
        prepareCalendarSession(namespace?.let { "pair:$it:" })
        prepareClipboardSession(namespace)
        syncFolderManager.selectPair(device.id, namespace)
        clipboardOutbox.ensureSession()

        TransportPriorityStore.load(applicationContext)
        macProfiles.project(device.id)
        val links = createSessionTransports(pairedDeviceStore, registry, mac)
        val router =
            TransportRouter(links.available, priorityChanges = TransportPriorityStore.order) {
                TransportPriorityStore.order.value
            }
        val sendMutex = Mutex()
        activeChannel = router to sendMutex
        val unpairRegistration = attachPeerUnpairChannel(router, sendMutex)
        val incomingFrames = links.available.map { link -> link.incoming.map { IncomingFrame(link, it) } }.merge()
        links.ble?.start()
        isSessionRunning = true
        try {
            runConnectionSession(
                runTransport = { runTransports(links.lan, links.usb, links.cloud) },
                syncOutbound = { syncOutbound(router, sendMutex, links.lan, device) },
                collectIncoming = {
                    incomingFrames.collect { incoming ->
                        handleIncoming(incoming, router, sendMutex, device, links.lan, registry)
                    }
                },
            )
        } finally {
            isSessionRunning = false
            activeChannel = null
            withContext(NonCancellable) {
                finishConnectionSession(unpairRegistration, links.lan, links.usb, links.cloud)
            }
        }
    }

    private suspend fun createSessionTransports(
        pairedDeviceStore: PairedDeviceDataStore,
        registry: PairingRegistry,
        mac: SavedMac,
    ): SessionTransports {
        val device = mac.device
        val expectedPeerKey = selectedPeerKey(registry, mac)
        val allowFallback = expectedPeerKey != null || registry.isOriginalPair(mac)
        val bleTransport =
            bleTransport ?: if (allowFallback) {
                createBleTransportIfAvailable(expectedPeerKey, mac.preparationNonce)?.also { this.bleTransport = it }
            } else {
                null
            }
        Log.i(TAG, "Starting connection session: priority=${TransportPriorityStore.order.value.joinToString(",")}")
        if (allowFallback && bleTransport == null) {
            Log.w(TAG, "BLE transport unavailable; other transports remain active")
        }
        val lanTransport =
            createLanTransport(
                device,
                pairedDeviceStore,
                mac.preparationNonce?.let {
                    LanPeerActivation(
                        device.id,
                        it,
                        registry.selectionRevision,
                        MessageCodec.encode(peerSettings.outgoingMessage()),
                    )
                },
                onFirstActivation(pairedDeviceStore, registry, mac),
            )
        val usbTransport = if (allowFallback) createUsbSession(expectedPeerKey) else null
        val cloudTransport =
            TransportPriorityStore.relaySetting.value
                ?.address
                .relayEndpoint()
                ?.takeIf { allowFallback && TransportPriorityStore.cloudFallbackEnabled.value }
                ?.let { createCloudTransport(device, expectedPeerKey, it) }
        return SessionTransports(lanTransport, usbTransport, bleTransport, cloudTransport)
    }

    private fun selectedPeerKey(
        registry: PairingRegistry,
        mac: SavedMac,
    ): ByteArray? {
        val saved = mac.x25519PublicKey?.hexBleKeyToBytes()
        return saved ?: if (registry.isOriginalPair(mac)) BlePeerIdentity.pinnedPublicKey(applicationContext) else null
    }

    private fun onFirstActivation(
        store: PairedDeviceDataStore,
        registry: PairingRegistry,
        mac: SavedMac,
    ): (suspend () -> Boolean)? {
        if (mac.preparationNonce == null || mac.activationConfirmed) return null
        return {
            store.confirmActivation(registry.selectionRevision, mac.device.id)
            true
        }
    }

    private fun prepareClipboardSession(namespace: String?) {
        if (clipboardNamespace != namespace || needsCoreRebuild) {
            clipboardNamespace = namespace
            historyRepository = ClipboardHistoryRepository.getInstance(applicationContext, namespace)
            replayLedger = ClipboardReplayLedger.getInstance(applicationContext, namespace)
            initializeCoreMessageHandling()
            needsCoreRebuild = false
        }
        ClipboardHistoryRepository.selectNamespace(namespace)
        peerSettings.selectProfile(namespace, historyRepository)
    }

    private fun prepareCalendarSession(namespace: String?) {
        CalendarInitialSyncGate.reset()
        calendarMutations =
            CalendarMutationCoordinator(
                applicationContext,
                serviceScope,
                calendarSyncSettings,
                reminderSyncSettings,
                namespace,
            )
        calendarSnapshots =
            CalendarSnapshotHandler(applicationContext, calendarSyncSettings, calendarMutations.retryPending, namespace)
        reminderSnapshots =
            ReminderSnapshotHandler(applicationContext, reminderSyncSettings, calendarMutations.retryPending, namespace)
    }

    private suspend fun finishConnectionSession(
        unpairRegistration: PeerUnpairRegistration,
        lanTransport: LanTransport?,
        usbTransport: UsbAccessoryTransport?,
        cloudTransport: CloudTransport?,
    ) {
        PeerUnpairChannel.detach(unpairRegistration)
        if (this.lanTransport === lanTransport) this.lanTransport = null
        if (this.usbTransport === usbTransport) this.usbTransport = null
        if (this.cloudTransport === cloudTransport) this.cloudTransport = null
        CableEndpoints.openOnDemand = null
        usbPortForward?.stopAll()
        usbPortForward = null
        notificationOutbox.onConnectionState(ConnectionState.DISCONNECTED)
        oneTimeCodeOutbox.onConnectionState(ConnectionState.DISCONNECTED)
        RemoteControlDispatcher.endUniversalControl()
        storageMessageHandler.invalidateThumbnails()
        ActiveTransportHolder.set(null)
        DataPlaneEndpoints.clearLan()
        fileTransferManager.setOutgoingRoute(null)
        publishConnectionState(ConnectionState.DISCONNECTED)
    }

    private fun createLanTransport(
        device: DeviceInfo,
        pairedDeviceStore: PairedDeviceDataStore,
        activation: LanPeerActivation?,
        onActivated: (suspend () -> Boolean)?,
    ): LanTransport =
        LanTransport(
            context = applicationContext,
            deviceInfo = device,
            activation = activation,
            onActivated = onActivated,
            onEndpointConnected = { host, port ->
                pairedDeviceStore.updateEndpoint(device, host, port)
            },
        ).also { lanTransport = it }

    private fun createUsbSession(expectedPeerKey: ByteArray?): UsbAccessoryTransport {
        val transport = UsbAccessoryTransport(applicationContext, expectedPeerKey).also { usbTransport = it }
        val portForward = UsbPortForward(transport, serviceScope).also { usbPortForward = it }
        CableEndpoints.openOnDemand = { remotePort ->
            if (transport.connectionState.value == ConnectionState.CONNECTED) {
                portForward.start(remotePort)
            } else {
                null
            }
        }
        return transport
    }

    private fun createCloudTransport(
        device: DeviceInfo,
        expectedPeerKey: ByteArray?,
        endpoint: CloudRelayEndpoint,
    ): CloudTransport =
        CloudTransport(
            applicationContext,
            pairId = device.id,
            endpoint = endpoint,
            expectedPeerKey = expectedPeerKey,
        ).also { cloudTransport = it }

    private suspend fun runTransports(
        lanTransport: LanTransport?,
        usbTransport: UsbAccessoryTransport?,
        cloudTransport: CloudTransport?,
    ): Nothing =
        coroutineScope {
            usbTransport?.let { transport -> launch { transport.run() } }
            cloudTransport?.let { transport -> launch { transport.run() } }
            lanTransport?.let { transport ->
                launch {
                    combine(transport.connectionState, hotspotTetheringMonitor.active) { state, tethering ->
                        state to tethering
                    }.distinctUntilChanged().collect { (state, tethering) ->
                        HotspotStateHolder.onLanConnectionStateChanged(state, tethering)
                        if (tethering != null) {
                            sendOnActiveChannel(
                                MessageCodec.encode(Message.HotspotStatus(active = tethering)),
                                DeliveryPolicy.LIVE_EVENT,
                            )
                        }
                    }
                }
                launch { transport.run() }
            }
            awaitCancellation()
        }

    private suspend fun attachPeerUnpairChannel(
        router: TransportRouter,
        sendMutex: Mutex,
    ): PeerUnpairRegistration =
        PeerUnpairChannel.attach {
            sendMutex.withLock {
                router.send(
                    MessageCodec.encode(Message.Unpair),
                    DeliveryPolicy.LIVE_EVENT,
                )
            }
        }

    private suspend fun syncOutbound(
        router: TransportRouter,
        sendMutex: Mutex,
        lanTransport: LanTransport?,
        device: DeviceInfo,
    ) = coroutineScope {
        val session = OutboundSessionContext(router, sendMutex)
        fileTransferManager.resumeOutgoingTransfers(device)
        notificationOutbox.onConnectionState(ConnectionState.DISCONNECTED)
        oneTimeCodeOutbox.onConnectionState(ConnectionState.DISCONNECTED)

        launchConnectionObservers(
            session,
            observeActiveTransport = { observeActiveTransport(router, sendMutex, lanTransport) },
            onLiveConnectionState = { state ->
                notificationOutbox.onConnectionState(state)
                oneTimeCodeOutbox.onConnectionState(state)
            },
            onConnectionState = ::publishConnectionState,
        )
        launch {
            syncOutboundClipboard(router, sendMutex)
        }
        launch {
            syncFolderManager.run(
                device = device,
                originDeviceId = localDeviceIdentity.getOrCreateId(),
                activeTransport = router.activeTransport(0, DeliveryPolicy.LATEST_STATE).map { it?.kind },
            )
        }
        launchLiveOutbound(
            session,
            { merge(notificationOutbox.events, oneTimeCodeOutbox.events) },
            { MusicSessionBridge.state },
            canSend = { it !is Message.OneTimeCode || oneTimeCodeOutbox.canSend(it) },
        )
        launch {
            syncMirrorControl(router, sendMutex)
        }
        launch {
            syncPeerSettings(router, sendMutex)
        }
        launch {
            syncNotificationAppCatalog(router, sendMutex)
        }
        launch {
            syncCalendarAndReminders(router, sendMutex)
        }
        syncPersonalOutbound(session, applicationContext)
        launchPeerHeartbeat(session, CONNECTION_HEARTBEAT_INTERVAL_MS, ::currentPeerStatus)
    }

    private suspend fun syncMirrorControl(
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        merge(MirrorControlEvents.outgoing, MacRemoteControlEvents.outgoing).collect { message ->
            sendMutex.withLock {
                router.send(MessageCodec.encode(message), DeliveryPolicy.LIVE_EVENT)
            }
        }
    }

    private suspend fun observeActiveTransport(
        router: TransportRouter,
        sendMutex: Mutex,
        lanTransport: LanTransport?,
    ) {
        router
            .activeTransport(payloadSize = 0, deliveryPolicy = DeliveryPolicy.LATEST_STATE)
            .collect { transport ->
                lanTransport?.expectsTraffic = transport === lanTransport
                storageMessageHandler.invalidateThumbnails()
                ActiveTransportHolder.set(transport)
                fileTransferManager.setOutgoingRoute(
                    if (transport != null && transport.kind != TransportKind.BLE) {
                        PairedDeviceDataStore(applicationContext).load()
                    } else {
                        null
                    },
                )
                if (transport?.kind == TransportKind.LAN) {
                    HotspotManager(this).dismissSettingsNotification()
                }
                if (transport != null) {
                    sendMutex.withLock {
                        router.send(
                            MessageCodec.encode(
                                currentPeerStatus(),
                            ),
                            DeliveryPolicy.LIVE_EVENT,
                        )
                    }
                }
            }
    }

    private suspend fun syncPeerSettings(
        router: TransportRouter,
        sendMutex: Mutex,
    ) = peerSettings.sync(router, sendMutex)

    private suspend fun syncNotificationAppCatalog(
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        var lastSentAt: Long? = null
        router
            .activeTransport(payloadSize = 0, deliveryPolicy = DeliveryPolicy.LIVE_EVENT)
            .filterNotNull()
            .collect { transport ->
                val now = android.os.SystemClock.elapsedRealtime()
                if (!shouldSendCatalog(transport.kind, lastSentAt, now)) return@collect
                val pages =
                    notificationCatalog
                        ?: withContext(Dispatchers.IO) { buildNotificationAppCatalog(applicationContext) }
                            .also { notificationCatalog = it }
                for (page in pages) {
                    val frame = MessageCodec.encode(page)
                    val sent =
                        sendMutex.withLock {
                            router.routeConnected(frame.size, DeliveryPolicy.LIVE_EVENT) === transport &&
                                router.send(frame, DeliveryPolicy.LIVE_EVENT)
                        }
                    if (!sent) return@collect
                }
                lastSentAt = android.os.SystemClock.elapsedRealtime()
            }
    }

    private suspend fun syncCalendarAndReminders(
        router: TransportRouter,
        sendMutex: Mutex,
    ) = coroutineScope {
        launch { syncCalendarRequests(router, sendMutex) }
        launch { syncReminderRequests(router, sendMutex) }
        launch { calendarMutations.sync(router, sendMutex) }
    }

    private suspend fun syncCalendarRequests(
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        combine(
            router.connectionState(payloadSize = 0, deliveryPolicy = DeliveryPolicy.LIVE_EVENT),
            calendarSyncSettings.enabled,
        ) { state, enabled -> state == ConnectionState.CONNECTED && enabled }
            .distinctUntilChanged()
            .collect { shouldRequest ->
                if (!shouldRequest) return@collect
                val request = Message.CalendarSnapshotRequest(requestId = UUID.randomUUID().toString())
                sendMutex.withLock {
                    router.send(MessageCodec.encode(request), DeliveryPolicy.LIVE_EVENT)
                }
            }
    }

    private suspend fun syncReminderRequests(
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        combine(
            router.connectionState(payloadSize = 0, deliveryPolicy = DeliveryPolicy.LIVE_EVENT),
            reminderSyncSettings.enabled,
        ) { state, enabled -> state == ConnectionState.CONNECTED && enabled }
            .distinctUntilChanged()
            .collect { shouldRequest ->
                if (!shouldRequest) return@collect
                val request = Message.ReminderSnapshotRequest(requestId = UUID.randomUUID().toString())
                sendMutex.withLock {
                    router.send(MessageCodec.encode(request), DeliveryPolicy.LIVE_EVENT)
                }
            }
    }

    private suspend fun syncOutboundClipboard(
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        syncCurrentClipboard(
            activeTransport =
                combine(
                    router.activeTransport(payloadSize = 0, deliveryPolicy = DeliveryPolicy.LATEST_STATE),
                    clipboardSyncSettingsStore.enabled,
                ) { transport, enabled -> transport?.kind.takeIf { enabled } },
            currentEvent = clipboardOutbox.currentEvent,
            send = { event -> sendMutex.withLock { sendClipboard(router, event) } },
        )
    }

    private suspend fun sendClipboard(
        router: TransportRouter,
        event: ClipboardOutboxEvent,
    ) {
        val originDeviceId = localDeviceIdentity.getOrCreateId()
        val message =
            when (val content = event.content) {
                is ClipboardContent.Text ->
                    Message.Clipboard(
                        text = content.value,
                        timestamp = event.timestamp,
                        eventId = event.eventId,
                        originDeviceId = originDeviceId,
                    )
                is ClipboardContent.Image ->
                    Message.ClipboardImage(
                        data = content.data,
                        mimeType = content.mimeType,
                        timestamp = event.timestamp,
                        eventId = event.eventId,
                        originDeviceId = originDeviceId,
                    )
            }
        router.send(
            MessageCodec.encode(message),
            DeliveryPolicy.LATEST_STATE,
        )
    }

    private suspend fun handleIncoming(
        incoming: IncomingFrame,
        router: TransportRouter,
        sendMutex: Mutex,
        device: DeviceInfo,
        lanTransport: LanTransport?,
        registry: PairingRegistry,
    ) {
        if (activeChannel?.first !== router) return
        val message =
            try {
                MessageCodec.decode(incoming.payload)
            } catch (e: SerializationException) {
                Log.w(TAG, "Dropping frame that failed to decode", e)
                null
            } catch (e: UnsupportedMessageEnvelopeVersion) {
                Log.w(TAG, "Dropping frame with an unsupported envelope version", e)
                null
            }
        if (message is Message.WallpaperPreview) return
        revalidateLan(message, incoming, lanTransport)
        if (!handleSessionCommand(message, incoming, registry, device.id) &&
            !handleLiveDeviceCommand(message, router, sendMutex)
        ) {
            handleFeatureMessage(message, router, sendMutex, device)
        }
    }

    private suspend fun revalidateLan(
        message: Message?,
        incoming: IncomingFrame,
        lanTransport: LanTransport?,
    ) {
        val cloudWhileLanActive =
            message != null &&
                incoming.transport.kind == TransportKind.CLOUD &&
                ActiveTransportHolder.current.value?.kind == TransportKind.LAN
        if (cloudWhileLanActive && lanTransport?.discardActiveSessionIfSilent() == true) {
            Log.i(TAG, "Authenticated INTERNET traffic superseded stale LAN")
        }
    }

    private suspend fun handleFeatureMessage(
        message: Message?,
        router: TransportRouter,
        sendMutex: Mutex,
        device: DeviceInfo,
    ) {
        val takenByFeature =
            storageMessageHandler.handle(message, router, sendMutex, device) ||
                dataPermissionMessages.handle(message, router, sendMutex) ||
                personalMessages.handle(message, router, sendMutex, device) ||
                calendarSnapshots.handle(message) ||
                reminderSnapshots.handle(message) ||
                calendarMutations.handle(message)
        if (!takenByFeature) coreMessages.handle(message, router, sendMutex, device)
    }

    private suspend fun handleSessionCommand(
        message: Message?,
        incoming: IncomingFrame,
        registry: PairingRegistry,
        macId: String,
    ): Boolean {
        when (message) {
            is Message.BleIdentity -> learnPeerKey(incoming, registry, message.staticPublicKey)
            Message.Unpair -> serviceScope.launch { handleRemoteUnpair(macId, registry.selectionRevision) }
            else -> return false
        }
        return true
    }

    private suspend fun sendOnActiveChannel(
        frame: ByteArray,
        deliveryPolicy: DeliveryPolicy = DeliveryPolicy.LATEST_STATE,
    ) {
        val channel = activeChannel ?: return
        val (router, mutex) = channel
        mutex.withLock {
            if (activeChannel === channel) router.send(frame, deliveryPolicy)
        }
    }

    private fun sendSharedLink(intent: Intent) {
        val url = validWebLink(intent.getStringExtra(EXTRA_SHARED_LINK).orEmpty()) ?: return
        serviceScope.launch {
            val message =
                Message.LinkHandoff(
                    requestId = UUID.randomUUID().toString(),
                    url = url,
                    createdAt = System.currentTimeMillis(),
                )
            sendOnActiveChannel(MessageCodec.encode(message), DeliveryPolicy.LIVE_EVENT)
        }
    }

    private fun handleRemoteScanResult(intent: Intent) {
        val requestId = intent.getStringExtra(EXTRA_REMOTE_SCAN_REQUEST_ID).orEmpty()
        val value = intent.getStringExtra(EXTRA_REMOTE_SCAN_VALUE).orEmpty()
        val payload =
            value.takeIf { it.length in 1..MAX_REMOTE_SCAN_VALUE_CHARS }?.let {
                RemoteScanPayload(
                    kind = intent.getStringExtra(EXTRA_REMOTE_SCAN_KIND).orEmpty(),
                    format = intent.getStringExtra(EXTRA_REMOTE_SCAN_FORMAT).orEmpty(),
                    value = it,
                )
            }
        serviceScope.launch {
            if (intent.getBooleanExtra(EXTRA_DOCUMENT_SCAN_READY, false)) {
                remoteScanController.completeDocument(requestId)
            } else {
                remoteScanController.complete(
                    requestId = requestId,
                    payload = payload,
                    error = intent.getStringExtra(EXTRA_REMOTE_SCAN_ERROR),
                )
            }
        }
    }

    private suspend fun sendCurrentPeerSettings() {
        sendOnActiveChannel(MessageCodec.encode(peerSettings.outgoingMessage()))
    }

    private suspend fun handleRemoteSyncSettings(message: Message.SyncSettings) {
        if (peerSettings.apply(message)) restart(applicationContext)
    }

    private suspend fun learnPeerKey(
        incoming: IncomingFrame,
        registry: PairingRegistry,
        key: ByteArray,
    ) {
        val mac = registry.activeMac
        if (mac == null || incoming.transport.kind != TransportKind.LAN || key.size != 32) return
        val store = PairedDeviceDataStore(applicationContext)
        if (!store.pinPeerKey(registry.selectionRevision, mac.device.id, key)) return
        if (registry.macs.size == 1 && mac.preparationNonce == null) {
            BlePeerIdentity.verifyOrEnroll(applicationContext, key)
        } else if (mac.x25519PublicKey == null) {
            restart(applicationContext)
        }
    }

    private suspend fun handleRemoteUnpair(
        id: String,
        revision: Long,
    ) = sessionChanges.withLock {
        val store = PairedDeviceDataStore(applicationContext)
        val current = store.registry.first()
        if (current.activeMacId != id || current.selectionRevision != revision) return@withLock
        current.activeMac?.let { removeActiveMac(store, current, it) }
        PairingResetEvents.emit()
    }

    private fun currentBatteryLevel(): Int? =
        getSystemService(BatteryManager::class.java)
            .getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY)
            .takeIf { it in 0..100 }

    private fun currentPeerStatus(): Message.PeerStatus {
        val notificationManager = getSystemService(NotificationManager::class.java)
        val audioManager = getSystemService(AudioManager::class.java)
        val battery = registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val batteryStatus = battery?.getIntExtra(BatteryManager.EXTRA_STATUS, -1)
        val ringerMode =
            when (audioManager.ringerMode) {
                AudioManager.RINGER_MODE_NORMAL -> "normal"
                AudioManager.RINGER_MODE_VIBRATE -> "vibrate"
                AudioManager.RINGER_MODE_SILENT -> "silent"
                else -> null
            }
        return Message.PeerStatus(
            batteryLevel = currentBatteryLevel(),
            timestamp = System.currentTimeMillis(),
            isCharging =
                batteryStatus == BatteryManager.BATTERY_STATUS_CHARGING ||
                    batteryStatus == BatteryManager.BATTERY_STATUS_FULL,
            isDoNotDisturbActive =
                when (notificationManager.currentInterruptionFilter) {
                    NotificationManager.INTERRUPTION_FILTER_ALL -> false
                    NotificationManager.INTERRUPTION_FILTER_UNKNOWN -> null
                    else -> true
                },
            hasNotificationPolicyAccess = notificationManager.isNotificationPolicyAccessGranted,
            ringerMode = ringerMode,
        )
    }

    private suspend fun handleLiveDeviceCommand(
        message: Message?,
        router: TransportRouter,
        sendMutex: Mutex,
    ): Boolean =
        when (message) {
            is Message.MusicCommand -> {
                if (!MusicSessionBridge.perform(message)) {
                    Log.i(TAG, "Ignored stale or unsupported music command")
                }
                true
            }
            is Message.PhoneModeCommand -> {
                applyPhoneModeCommand(message)
                sendMutex.withLock {
                    router.send(MessageCodec.encode(currentPeerStatus()), DeliveryPolicy.LIVE_EVENT)
                }
                true
            }
            else -> false
        }

    private fun applyPhoneModeCommand(command: Message.PhoneModeCommand) {
        if (!phoneModeCommandGate.accept(command, System.currentTimeMillis())) return
        try {
            when (command.mode) {
                "dnd" -> setPhoneDoNotDisturb(command.value)
                "ringer" -> setPhoneRingerMode(command.value)
            }
        } catch (error: SecurityException) {
            Log.w(TAG, "Phone mode permission denied", error)
        }
    }

    private fun setPhoneDoNotDisturb(value: String) {
        val manager = getSystemService(NotificationManager::class.java)
        val filter =
            when (value) {
                "on" -> NotificationManager.INTERRUPTION_FILTER_PRIORITY
                "off" -> NotificationManager.INTERRUPTION_FILTER_ALL
                else -> null
            }
        if (manager.isNotificationPolicyAccessGranted && filter != null) manager.setInterruptionFilter(filter)
    }

    private fun setPhoneRingerMode(value: String) {
        val mode =
            when (value) {
                "normal" -> AudioManager.RINGER_MODE_NORMAL
                "vibrate" -> AudioManager.RINGER_MODE_VIBRATE
                "silent" -> null
                else -> null
            }
        if (mode != null) getSystemService(AudioManager::class.java).ringerMode = mode
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun wakeTransports() {
        lanTransport?.reconnectRequests?.request()
        usbTransport?.reconnectRequests?.request()
        cloudTransport?.reconnectRequests?.request()
    }

    override fun onDestroy() {
        stopClipboardObservation?.invoke()
        stopClipboardObservation = null
        if (instance === this) instance = null
        connectionWakeMonitor?.close()
        connectionWakeMonitor = null
        isSessionRunning = false
        smsStoreObserver?.let(contentResolver::unregisterContentObserver)
        smsStoreObserver = null
        lanTransport?.stop()
        usbTransport?.stop()
        cloudTransport?.stop()
        lanTransport = null
        bleTransport?.stop()
        bleTransport = null
        notificationOutbox.onConnectionState(ConnectionState.DISCONNECTED)
        oneTimeCodeOutbox.onConnectionState(ConnectionState.DISCONNECTED)
        ActiveTransportHolder.set(null)
        fileTransferManager.setOutgoingRoute(null)
        ConnectionStateHolder.set(ConnectionState.DISCONNECTED)
        PeerBatteryHolder.set(null)
        HotspotStateHolder.set(HotspotStatus.Idle)
        hotspotTetheringMonitor.stop()
        findPhoneController.close()
        remoteScanController.close()
        if (::storageMessageHandler.isInitialized) storageMessageHandler.close()
        serviceScope.cancel()
        super.onDestroy()
    }

    private fun notificationDeviceName(intent: Intent?): String =
        intent
            ?.getStringExtra(EXTRA_DEVICE_NAME)
            ?.takeIf(String::isNotBlank)
            ?: getSharedPreferences(NOTIFICATION_DEVICE_PREFS, MODE_PRIVATE)
                .getString(NOTIFICATION_DEVICE_NAME_KEY, null)
                ?.takeIf(String::isNotBlank)
            ?: getString(R.string.connection_notification_default_device)

    private fun publishConnectionState(state: ConnectionState) {
        ConnectionStateHolder.set(state)
        showConnectionNotification(state)
    }

    private fun showConnectionNotification(state: ConnectionState = ConnectionStateHolder.current.value) {
        startForeground(
            CONNECTION_NOTIFICATION_ID,
            buildConnectionNotification(foregroundDeviceName, state),
        )
    }

    companion object {
        @Volatile private var instance: ConnectionService? = null

        internal fun restoreConnectionNotification() {
            val service = instance ?: return
            val manager = service.getSystemService(NotificationManager::class.java)
            if (manager.activeNotifications.none { it.id == CONNECTION_NOTIFICATION_ID && it.tag == null }) {
                service.showConnectionNotification()
            }
        }

        internal suspend fun selectMac(
            macId: String,
            candidate: PairingPayload?,
            expectedRevision: Long,
            confirmedOperations: Set<MacSwitchOperation>,
        ): Set<MacSwitchOperation> {
            val service = instance ?: throw IOException("Connection service is unavailable")
            return service.serviceScope
                .async {
                    service.changeMac(macId, candidate, expectedRevision, confirmedOperations)
                }.await()
        }

        internal suspend fun forgetMac(
            macId: String,
            expectedRevision: Long,
        ) {
            val service = instance ?: throw IOException("Connection service is unavailable")
            service.serviceScope.async { service.forgetMac(macId, expectedRevision) }.await()
        }

        @Volatile
        internal var isSessionRunning = false
            private set

        private const val ACTION_REPORT_HOTSPOT_SETTINGS =
            "com.skeinlink.app.action.REPORT_HOTSPOT_SETTINGS"
        internal const val ACTION_STOP_FIND_PHONE = "com.skeinlink.app.action.STOP_FIND_PHONE"
        internal const val ACTION_REMOTE_SCAN_RESULT = "com.skeinlink.app.action.REMOTE_SCAN_RESULT"
        const val ACTION_RECONFIGURE = "com.skeinlink.app.action.RECONFIGURE_TRANSPORT"
        private const val ACTION_SHARE_FILES = "com.skeinlink.app.action.SHARE_FILES"
        private const val ACTION_SHARE_LINK = "com.skeinlink.app.action.SHARE_LINK"
        private const val EXTRA_DEVICE_NAME = "com.skeinlink.app.extra.DEVICE_NAME"
        private const val EXTRA_SHARED_URIS = "com.skeinlink.app.extra.SHARED_URIS"
        private const val EXTRA_SHARED_LINK = "com.skeinlink.app.extra.SHARED_LINK"
        private const val EXTRA_HOTSPOT_ERROR = "com.skeinlink.app.extra.HOTSPOT_ERROR"
        internal const val EXTRA_REMOTE_SCAN_REQUEST_ID = "com.skeinlink.app.extra.REMOTE_SCAN_REQUEST_ID"
        internal const val EXTRA_DOCUMENT_SCAN_READY = "com.skeinlink.app.extra.DOCUMENT_SCAN_READY"
        internal const val EXTRA_REMOTE_SCAN_KIND = "com.skeinlink.app.extra.REMOTE_SCAN_KIND"
        internal const val EXTRA_REMOTE_SCAN_FORMAT = "com.skeinlink.app.extra.REMOTE_SCAN_FORMAT"
        internal const val EXTRA_REMOTE_SCAN_VALUE = "com.skeinlink.app.extra.REMOTE_SCAN_VALUE"
        internal const val EXTRA_REMOTE_SCAN_ERROR = "com.skeinlink.app.extra.REMOTE_SCAN_ERROR"

        fun start(
            context: Context,
            deviceName: String,
        ) {
            context
                .getSharedPreferences(NOTIFICATION_DEVICE_PREFS, Context.MODE_PRIVATE)
                .edit()
                .putString(NOTIFICATION_DEVICE_NAME_KEY, deviceName)
                .apply()
            context.startForegroundService(
                Intent(context, ConnectionService::class.java).putExtra(EXTRA_DEVICE_NAME, deviceName),
            )
            ConnectionBootState.recordStarted(context)
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, ConnectionService::class.java))
            context
                .getSharedPreferences(NOTIFICATION_DEVICE_PREFS, Context.MODE_PRIVATE)
                .edit()
                .remove(NOTIFICATION_DEVICE_NAME_KEY)
                .apply()
        }

        fun shareFiles(
            context: Context,
            uris: List<Uri>,
        ) {
            val unique = uris.distinct()
            if (unique.isEmpty()) return
            val clipData = ClipData.newRawUri("Skein Link files", unique.first())
            unique.drop(1).forEach { clipData.addItem(ClipData.Item(it)) }
            context.startForegroundService(
                Intent(context, ConnectionService::class.java).apply {
                    action = ACTION_SHARE_FILES
                    this.clipData = clipData
                    addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                    putParcelableArrayListExtra(EXTRA_SHARED_URIS, ArrayList(unique))
                },
            )
        }

        fun shareLink(
            context: Context,
            url: String,
        ) {
            require(validWebLink(url) != null)
            context.startForegroundService(
                Intent(context, ConnectionService::class.java)
                    .setAction(ACTION_SHARE_LINK)
                    .putExtra(EXTRA_SHARED_LINK, url),
            )
        }

        fun reportHotspotSettingsResult(
            context: Context,
            error: String?,
        ) {
            context.startForegroundService(
                Intent(context, ConnectionService::class.java).apply {
                    action = ACTION_REPORT_HOTSPOT_SETTINGS
                    error?.let { putExtra(EXTRA_HOTSPOT_ERROR, it) }
                },
            )
        }

        fun restart(context: Context) {
            context.startForegroundService(
                Intent(context, ConnectionService::class.java).setAction(ACTION_RECONFIGURE),
            )
        }
    }
}

private data class SessionTransports(
    val lan: LanTransport?,
    val usb: UsbAccessoryTransport?,
    val ble: BleTransport?,
    val cloud: CloudTransport?,
) {
    val available: List<Transport> = listOfNotNull(lan, usb, ble, cloud)
}

private fun PairingRegistry.isOriginalPair(mac: SavedMac): Boolean =
    mac.preparationNonce == null && macs.size == 1 && selectionRevision == mac.trustRevision

private data class IncomingFrame(
    val transport: Transport,
    val payload: ByteArray,
)

internal fun connectionNotificationTextRes(state: ConnectionState): Int =
    if (state == ConnectionState.CONNECTED) {
        R.string.connection_notification_text
    } else {
        R.string.connection_notification_disconnected
    }

private fun Service.createBleTransportIfAvailable(
    expectedPeerKey: ByteArray?,
    nonce: String?,
): BleTransport? {
    val hasPermissions =
        ContextCompat.checkSelfPermission(this, Manifest.permission.BLUETOOTH_ADVERTISE) ==
            PackageManager.PERMISSION_GRANTED &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.BLUETOOTH_CONNECT) ==
            PackageManager.PERMISSION_GRANTED
    val hasBle = packageManager.hasSystemFeature(PackageManager.FEATURE_BLUETOOTH_LE)
    return if (hasPermissions && hasBle) {
        if (nonce == null) {
            BleTransport(applicationContext, expectedPeerKey)
        } else {
            BleTransport(applicationContext, expectedPeerKey, pairingBleDiscoveryUuid(nonce))
        }
    } else {
        Log.w(TAG, "BLE fallback disabled: permission or BLE support is unavailable")
        null
    }
}

internal data class MacSwitchOperation(
    val kind: Kind,
    val id: String,
) {
    enum class Kind {
        FILES,
        SCREEN,
        MEDIA,
        SCAN,
    }
}

private val RUNNING_TRANSFERS =
    setOf(FileTransferState.PREPARING, FileTransferState.QUEUED, FileTransferState.IN_PROGRESS)

internal fun SavedMac.dataNamespace(): String? = preparationNonce?.let { "mac-$trustRevision" }

private fun ScreenMirrorStage.isRunning(): Boolean =
    this == ScreenMirrorStage.CONNECTING || this == ScreenMirrorStage.STREAMING
