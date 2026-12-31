package com.skeinlink.transportble

import android.annotation.SuppressLint
import android.app.KeyguardManager
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothGattDescriptor
import android.bluetooth.BluetoothGattServer
import android.bluetooth.BluetoothGattServerCallback
import android.bluetooth.BluetoothGattService
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.bluetooth.le.AdvertiseCallback
import android.bluetooth.le.AdvertiseData
import android.bluetooth.le.AdvertiseSettings
import android.bluetooth.le.BluetoothLeAdvertiser
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.os.SystemClock
import android.os.UserManager
import android.util.Log
import com.skeinlink.core.crypto.BleCiphertextRejected
import com.skeinlink.core.crypto.BleSessionCipher
import com.skeinlink.core.crypto.SessionDomain
import com.skeinlink.core.crypto.SkeinLinkNoiseResponder
import com.skeinlink.core.crypto.SkeinLinkNoiseSession
import com.skeinlink.core.pairing.ActivePeerPlatformHolder
import com.skeinlink.core.protocol.Frame
import com.skeinlink.core.transport.BleFrameCodec
import com.skeinlink.core.transport.BleFrameReassembler
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.chunkPayload
import com.skeinlink.identity.BlePeerIdentity
import com.skeinlink.identity.BleStaticIdentity
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeout
import java.util.concurrent.atomic.AtomicInteger

private const val TAG = "BleGattServer"
private const val ATT_HEADER_OVERHEAD = 3
private const val DEFAULT_ATT_MTU = 23
private const val NOTIFY_TIMEOUT_MS = 5_000L
private const val BLE_FRAME_HEADER_SIZE = 6
private const val MAXIMUM_GATT_ATTRIBUTE_VALUE_BYTES = 512

private class BleNotificationException(
    message: String,
    cause: Throwable? = null,
) : Exception(message, cause)

internal fun maximumBleChunkDataSize(negotiatedMtu: Int): Int {
    val maximumNotificationValueSize =
        minOf(negotiatedMtu - ATT_HEADER_OVERHEAD, MAXIMUM_GATT_ATTRIBUTE_VALUE_BYTES)
    return (maximumNotificationValueSize - BLE_FRAME_HEADER_SIZE).coerceAtLeast(1)
}

internal fun cccdReadSlice(
    value: ByteArray?,
    offset: Int,
): ByteArray? {
    val effective = if (value == null || value.isEmpty()) byteArrayOf(0x00, 0x00) else value
    if (offset < 0 || offset > effective.size) return null
    return effective.copyOfRange(offset, effective.size)
}

internal fun shouldAdoptRestoredBleCentral(
    shouldRun: Boolean,
    serviceReady: Boolean,
    activeDeviceAddress: String?,
    characteristicId: String,
): Boolean =
    shouldRun &&
        serviceReady &&
        activeDeviceAddress == null &&
        characteristicId == GattProfile.CONTROL_CHARACTERISTIC_UUID.toString()

@SuppressLint("MissingPermission")
@Suppress("TooManyFunctions")
class BleGattServerManager(
    context: Context,
    expectedPeerKey: ByteArray? = null,
    private val discoveryUuid: java.util.UUID = GattProfile.SERVICE_UUID,
) {
    private val context = context.applicationContext
    private val bluetoothManager = context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager

    private var gattServer: BluetoothGattServer? = null
    private var advertiser: BluetoothLeAdvertiser? = null
    private val proximityBeacon = BleProximityBeacon()
    private var proximityId: java.util.UUID? = null
    private val reconnectWindow = BleReconnectWindow()
    private val advertisingHandler = Handler(Looper.getMainLooper())
    private val resumeStandby = Runnable { startAdvertising() }

    @Volatile
    private var shouldRun = false

    @Volatile
    private var serviceReady = false

    private var adapterReceiverRegistered = false

    @Volatile
    private var connectedDevice: BluetoothDevice? = null
    private var negotiatedMtu = DEFAULT_ATT_MTU

    private var sendCipher: BleSessionCipher? = null
    private var receiveCipher: BleSessionCipher? = null
    private val msgIdCounter = AtomicInteger(0)
    private val clipboardDecoder = ClipboardFrameDecoder()
    private val pinnedPeer = expectedPeerKey?.copyOf()
    private val handshakeResponder = BleHandshakeResponder(context, pinnedPeer)
    private var unlockReply: Job? = null
    private val preparedWrites = PreparedWriteBuffer()

    private val notifyMutex = Mutex()
    private var pendingNotify: CompletableDeferred<Unit>? = null
    private val handshakeNotifications = BleHandshakeNotificationTracker()

    val connectionState = MutableStateFlow(ConnectionState.DISCONNECTED)

    var remoteStaticPublicKey: ByteArray? = null
        private set
    private val incomingChannel =
        Channel<ByteArray>(capacity = 1, onBufferOverflow = BufferOverflow.DROP_OLDEST)
    val incoming: Flow<ByteArray> = incomingChannel.receiveAsFlow()

    private lateinit var controlCharacteristic: BluetoothGattCharacteristic
    private lateinit var clipboardCharacteristic: BluetoothGattCharacteristic
    private lateinit var notifyPushCharacteristic: BluetoothGattCharacteristic

    @Synchronized
    fun start() {
        shouldRun = true
        registerAdapterStateReceiver()
        if (bluetoothManager.adapter?.isEnabled == true) {
            openGattServerIfNeeded()
        } else {
            Log.i(TAG, "Waiting for Bluetooth to turn on before starting the GATT server")
        }
    }

    @Synchronized
    private fun openGattServerIfNeeded() {
        if (!shouldRun || gattServer != null || bluetoothManager.adapter?.isEnabled != true) return
        serviceReady = false
        controlCharacteristic =
            BluetoothGattCharacteristic(
                GattProfile.CONTROL_CHARACTERISTIC_UUID,
                BluetoothGattCharacteristic.PROPERTY_WRITE or
                    BluetoothGattCharacteristic.PROPERTY_WRITE_NO_RESPONSE or
                    BluetoothGattCharacteristic.PROPERTY_NOTIFY,
                BluetoothGattCharacteristic.PERMISSION_WRITE,
            ).apply { addDescriptor(newCccd()) }

        clipboardCharacteristic =
            BluetoothGattCharacteristic(
                GattProfile.CLIPBOARD_CHARACTERISTIC_UUID,
                BluetoothGattCharacteristic.PROPERTY_WRITE or
                    BluetoothGattCharacteristic.PROPERTY_WRITE_NO_RESPONSE or
                    BluetoothGattCharacteristic.PROPERTY_NOTIFY,
                BluetoothGattCharacteristic.PERMISSION_WRITE,
            ).apply { addDescriptor(newCccd()) }

        notifyPushCharacteristic =
            BluetoothGattCharacteristic(
                GattProfile.NOTIFY_PUSH_CHARACTERISTIC_UUID,
                BluetoothGattCharacteristic.PROPERTY_NOTIFY,
                0,
            ).apply { addDescriptor(newCccd()) }

        val service =
            BluetoothGattService(GattProfile.SERVICE_UUID, BluetoothGattService.SERVICE_TYPE_PRIMARY).apply {
                addCharacteristic(controlCharacteristic)
                addCharacteristic(clipboardCharacteristic)
                addCharacteristic(notifyPushCharacteristic)
            }

        val server = bluetoothManager.openGattServer(context, gattServerCallback)
        if (server == null) {
            Log.w(TAG, "Could not open the BLE GATT server")
            return
        }
        gattServer = server
        if (!server.addService(service)) {
            Log.w(TAG, "Could not register the SkeinLink BLE service")
            closeGattResources()
        }
    }

    @Synchronized
    fun stop() {
        shouldRun = false
        unregisterAdapterStateReceiver()
        closeGattResources()
    }

    @Synchronized
    private fun closeGattResources() {
        advertisingHandler.removeCallbacks(resumeStandby)
        reconnectWindow.clear()
        if (bluetoothManager.adapter?.isEnabled == true) {
            advertiser?.stopAdvertising(advertiseCallback)
        }
        advertiser = null
        connectedDevice?.let { gattServer?.cancelConnection(it) }
        gattServer?.close()
        gattServer = null
        serviceReady = false
        pendingNotify?.completeExceptionally(BleNotificationException("BLE transport stopped"))
        pendingNotify = null
        resetSession()
        connectionState.value = ConnectionState.DISCONNECTED
    }

    private val adapterStateReceiver =
        object : BroadcastReceiver() {
            override fun onReceive(
                receiverContext: Context?,
                intent: Intent?,
            ) {
                if (intent?.action != android.bluetooth.BluetoothAdapter.ACTION_STATE_CHANGED) return
                when (
                    intent.getIntExtra(
                        android.bluetooth.BluetoothAdapter.EXTRA_STATE,
                        android.bluetooth.BluetoothAdapter.ERROR,
                    )
                ) {
                    android.bluetooth.BluetoothAdapter.STATE_TURNING_OFF,
                    android.bluetooth.BluetoothAdapter.STATE_OFF,
                    -> {
                        Log.i(TAG, "Bluetooth turned off; invalidating the GATT server")
                        closeGattResources()
                    }
                    android.bluetooth.BluetoothAdapter.STATE_ON -> {
                        if (shouldRun) {
                            Log.i(TAG, "Bluetooth turned on; recreating the GATT server")
                            closeGattResources()
                            openGattServerIfNeeded()
                        }
                    }
                }
            }
        }

    private fun registerAdapterStateReceiver() {
        if (adapterReceiverRegistered) return
        val filter = IntentFilter(android.bluetooth.BluetoothAdapter.ACTION_STATE_CHANGED)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            context.registerReceiver(adapterStateReceiver, filter, Context.RECEIVER_EXPORTED)
        } else {
            @Suppress("DEPRECATION")
            context.registerReceiver(adapterStateReceiver, filter)
        }
        adapterReceiverRegistered = true
    }

    private fun unregisterAdapterStateReceiver() {
        if (!adapterReceiverRegistered) return
        context.unregisterReceiver(adapterStateReceiver)
        adapterReceiverRegistered = false
    }

    suspend fun send(payload: ByteArray) = sendOn(clipboardCharacteristic, payload)

    suspend fun sendNotification(payload: ByteArray) = sendOn(notifyPushCharacteristic, payload)

    private suspend fun sendOn(
        characteristic: BluetoothGattCharacteristic,
        payload: ByteArray,
        expectedCipher: BleSessionCipher? = null,
    ) {
        val cipher = sendCipher?.takeIf { expectedCipher == null || it === expectedCipher } ?: return
        val device = connectedDevice ?: return

        val ciphertext = cipher.encrypt(payload)
        val msgId = msgIdCounter.getAndIncrement() and 0xFFFF
        val maxChunkDataSize = maximumBleChunkDataSize(negotiatedMtu)
        val chunks = chunkPayload(msgId, ciphertext, maxChunkDataSize)

        try {
            for (chunk in chunks) {
                notifyCharacteristic(device, characteristic, BleFrameCodec.encode(chunk))
            }
        } catch (e: BleNotificationException) {
            Log.w(TAG, "BLE delivery interrupted: ${e.message}")
        }
    }

    @Suppress("DEPRECATION")
    private suspend fun notifyCharacteristic(
        device: BluetoothDevice,
        characteristic: BluetoothGattCharacteristic,
        value: ByteArray,
    ) {
        notifyMutex.withLock {
            val server = gattServer ?: return
            val deferred = CompletableDeferred<Unit>()
            pendingNotify = deferred
            characteristic.value = value
            val enqueued = server.notifyCharacteristicChanged(device, characteristic, false)
            if (!enqueued) {
                pendingNotify = null
                throw BleNotificationException("BLE notification was rejected before enqueue")
            }
            try {
                withTimeout(NOTIFY_TIMEOUT_MS) { deferred.await() }
            } catch (e: TimeoutCancellationException) {
                throw BleNotificationException("BLE notification callback timed out", e)
            } finally {
                if (pendingNotify === deferred) {
                    pendingNotify = null
                }
            }
        }
    }

    @Suppress("DEPRECATION")
    @Synchronized
    private fun resetSession() {
        unlockReply?.cancel()
        unlockReply = null
        proximityBeacon.stop()
        proximityId = null
        connectedDevice = null
        sendCipher = null
        receiveCipher = null
        remoteStaticPublicKey = null
        handshakeNotifications.clear()
        handshakeResponder.reset()
        negotiatedMtu = DEFAULT_ATT_MTU
        msgIdCounter.set(0)
        clipboardDecoder.reset()
        preparedWrites.clear()
        if (::controlCharacteristic.isInitialized) {
            listOf(controlCharacteristic, clipboardCharacteristic, notifyPushCharacteristic).forEach { char ->
                char.getDescriptor(GattProfile.CLIENT_CHARACTERISTIC_CONFIG_UUID)?.value =
                    BluetoothGattDescriptor.DISABLE_NOTIFICATION_VALUE
            }
        }
        while (incomingChannel.tryReceive().isSuccess) {
        }
    }

    @Synchronized
    private fun startAdvertising() {
        if (!shouldRun || !serviceReady || connectedDevice != null) return
        val bleAdvertiser = bluetoothManager.adapter?.bluetoothLeAdvertiser
        if (bleAdvertiser == null) {
            Log.w(TAG, "No BLE advertiser available on this device")
            return
        }
        bleAdvertiser.stopAdvertising(advertiseCallback)
        advertiser = bleAdvertiser

        advertisingHandler.removeCallbacks(resumeStandby)
        val remaining = reconnectWindow.remainingMs(SystemClock.elapsedRealtime())
        val mode =
            if (remaining > 0) {
                AdvertiseSettings.ADVERTISE_MODE_LOW_LATENCY
            } else {
                AdvertiseSettings.ADVERTISE_MODE_LOW_POWER
            }
        val settings =
            AdvertiseSettings
                .Builder()
                .setAdvertiseMode(mode)
                .setTimeout(remaining)
                .setTxPowerLevel(AdvertiseSettings.ADVERTISE_TX_POWER_MEDIUM)
                .setConnectable(true)
                .build()
        val data =
            AdvertiseData
                .Builder()
                .setIncludeDeviceName(false)
                .addServiceUuid(android.os.ParcelUuid(discoveryUuid))
                .build()
        bleAdvertiser.startAdvertising(settings, data, advertiseCallback)
        if (remaining > 0) advertisingHandler.postDelayed(resumeStandby, remaining.toLong())
    }

    private val advertiseCallback =
        object : AdvertiseCallback() {
            override fun onStartSuccess(settingsInEffect: AdvertiseSettings) {
                Log.i(TAG, "BLE advertising started mode=${settingsInEffect.mode}")
            }

            override fun onStartFailure(errorCode: Int) {
                Log.w(TAG, "BLE advertising failed to start: $errorCode")
            }
        }

    private val gattServerCallback =
        object : BluetoothGattServerCallback() {
            override fun onServiceAdded(
                status: Int,
                service: BluetoothGattService,
            ) {
                if (service.uuid != GattProfile.SERVICE_UUID) return
                if (status == BluetoothGatt.GATT_SUCCESS && shouldRun && gattServer != null) {
                    serviceReady = true
                    Log.i(TAG, "BLE GATT service registered")
                    startAdvertising()
                } else {
                    Log.w(TAG, "Could not finish registering the SkeinLink BLE service: status $status")
                    closeGattResources()
                }
            }

            override fun onConnectionStateChange(
                device: BluetoothDevice,
                status: Int,
                newState: Int,
            ) {
                when (newState) {
                    BluetoothProfile.STATE_CONNECTED -> {
                        if (!serviceReady) {
                            Log.i(TAG, "Rejecting a restored BLE central before the GATT service is ready")
                            gattServer?.cancelConnection(device)
                            return
                        }
                        val activeDevice = connectedDevice
                        if (activeDevice != null && activeDevice.address != device.address) {
                            Log.i(TAG, "Rejecting an additional BLE central while the paired Mac is connected")
                            gattServer?.cancelConnection(device)
                            return
                        }
                        synchronized(this@BleGattServerManager) {
                            connectedDevice = device
                            advertisingHandler.removeCallbacks(resumeStandby)
                            advertiser?.stopAdvertising(advertiseCallback)
                        }
                        connectionState.value = ConnectionState.CONNECTING
                    }
                    BluetoothProfile.STATE_DISCONNECTED -> {
                        if (connectedDevice?.address == device.address) {
                            if (connectionState.value == ConnectionState.CONNECTED) {
                                reconnectWindow.onAuthenticatedDisconnect(SystemClock.elapsedRealtime())
                            }
                            resetSession()
                            connectionState.value = ConnectionState.DISCONNECTED
                        }
                        if (
                            connectedDevice == null &&
                            shouldRun &&
                            bluetoothManager.adapter?.isEnabled == true
                        ) {
                            startAdvertising()
                        }
                    }
                }
            }

            override fun onMtuChanged(
                device: BluetoothDevice,
                mtu: Int,
            ) {
                negotiatedMtu = mtu
            }

            override fun onCharacteristicWriteRequest(
                device: BluetoothDevice,
                requestId: Int,
                characteristic: BluetoothGattCharacteristic,
                preparedWrite: Boolean,
                responseNeeded: Boolean,
                offset: Int,
                value: ByteArray,
            ) {
                if (preparedWrite) {
                    val accepted =
                        preparedWrites.append(
                            deviceId = device.address,
                            characteristicId = characteristic.uuid.toString(),
                            offset = offset,
                            value = value,
                        )
                    if (responseNeeded) {
                        val status = if (accepted) BluetoothGatt.GATT_SUCCESS else BluetoothGatt.GATT_FAILURE
                        gattServer?.sendResponse(device, requestId, status, offset, value)
                    }
                } else {
                    if (responseNeeded) {
                        gattServer?.sendResponse(device, requestId, BluetoothGatt.GATT_SUCCESS, offset, null)
                    }
                    handleCharacteristicWrite(device, characteristic.uuid.toString(), value)
                }
            }

            override fun onExecuteWrite(
                device: BluetoothDevice,
                requestId: Int,
                execute: Boolean,
            ) {
                val writes = preparedWrites.take(device.address)
                gattServer?.sendResponse(device, requestId, BluetoothGatt.GATT_SUCCESS, 0, null)
                if (execute) {
                    writes.forEach { (characteristicId, value) ->
                        handleCharacteristicWrite(device, characteristicId, value)
                    }
                }
            }

            override fun onCharacteristicReadRequest(
                device: BluetoothDevice,
                requestId: Int,
                offset: Int,
                characteristic: BluetoothGattCharacteristic,
            ) {
                gattServer?.sendResponse(device, requestId, BluetoothGatt.GATT_READ_NOT_PERMITTED, offset, null)
            }

            @Suppress("DEPRECATION")
            override fun onDescriptorReadRequest(
                device: BluetoothDevice,
                requestId: Int,
                offset: Int,
                descriptor: BluetoothGattDescriptor,
            ) {
                val slice = cccdReadSlice(descriptor.value, offset)
                if (slice == null) {
                    gattServer?.sendResponse(device, requestId, BluetoothGatt.GATT_INVALID_OFFSET, offset, null)
                } else {
                    gattServer?.sendResponse(device, requestId, BluetoothGatt.GATT_SUCCESS, offset, slice)
                }
            }

            @Suppress("DEPRECATION")
            override fun onDescriptorWriteRequest(
                device: BluetoothDevice,
                requestId: Int,
                descriptor: BluetoothGattDescriptor,
                preparedWrite: Boolean,
                responseNeeded: Boolean,
                offset: Int,
                value: ByteArray,
            ) {
                descriptor.value = value
                if (responseNeeded) {
                    gattServer?.sendResponse(device, requestId, BluetoothGatt.GATT_SUCCESS, offset, null)
                }
            }

            override fun onNotificationSent(
                device: BluetoothDevice,
                status: Int,
            ) {
                val completesSession = handshakeNotifications.completed()
                if (completesSession != null) {
                    if (status == BluetoothGatt.GATT_SUCCESS && completesSession) {
                        markSessionEstablished("handshake notification acknowledged")
                    } else if (status != BluetoothGatt.GATT_SUCCESS) {
                        Log.w(TAG, "BLE handshake response failed: status $status")
                        gattServer?.cancelConnection(device)
                        resetSession()
                        connectionState.value = ConnectionState.DISCONNECTED
                        if (bluetoothManager.adapter?.isEnabled == true) {
                            startAdvertising()
                        }
                    }
                    return
                }
                val deferred = pendingNotify ?: return
                pendingNotify = null
                if (status == BluetoothGatt.GATT_SUCCESS) {
                    deferred.complete(Unit)
                } else {
                    deferred.completeExceptionally(BleNotificationException("Notification failed: status $status"))
                }
            }
        }

    @Suppress("DEPRECATION")
    @Synchronized
    private fun handleControlWrite(
        device: BluetoothDevice,
        value: ByteArray,
    ) {
        val response =
            handshakeResponder.receive(value) ?: run {
                gattServer?.cancelConnection(device)
                resetSession()
                connectionState.value = ConnectionState.DISCONNECTED
                if (bluetoothManager.adapter?.isEnabled == true) {
                    startAdvertising()
                }
                return
            }
        response.session?.let { session ->
            sendCipher = session.sendCipher
            receiveCipher = session.receiveCipher
            remoteStaticPublicKey = session.remoteStaticPublicKey
            proximityBeacon.stop()
            proximityId = proximityUuid(ActivePeerPlatformHolder.currentType, session.handshakeHash)
        }
        controlCharacteristic.value = response.message
        handshakeNotifications.enqueued(completesSession = response.session != null)
        if (gattServer?.notifyCharacteristicChanged(device, controlCharacteristic, false) != true) {
            handshakeNotifications.clear()
            Log.w(TAG, "Could not enqueue the BLE handshake response")
            gattServer?.cancelConnection(device)
            resetSession()
            connectionState.value = ConnectionState.DISCONNECTED
            if (bluetoothManager.adapter?.isEnabled == true) {
                startAdvertising()
            }
        }
    }

    private fun handleCharacteristicWrite(
        device: BluetoothDevice,
        characteristicId: String,
        value: ByteArray,
    ) {
        if (connectedDevice?.address != device.address) {
            val adopted =
                synchronized(this) {
                    if (
                        shouldAdoptRestoredBleCentral(
                            shouldRun = shouldRun,
                            serviceReady = serviceReady,
                            activeDeviceAddress = connectedDevice?.address,
                            characteristicId = characteristicId,
                        )
                    ) {
                        Log.i(TAG, "Adopting already-connected BLE central on CONTROL write")
                        advertisingHandler.removeCallbacks(resumeStandby)
                        advertiser?.stopAdvertising(advertiseCallback)
                        connectedDevice = device
                        sendCipher = null
                        receiveCipher = null
                        remoteStaticPublicKey = null
                        handshakeNotifications.clear()
                        handshakeResponder.reset()
                        clipboardDecoder.reset()
                        connectionState.value = ConnectionState.CONNECTING
                        true
                    } else {
                        false
                    }
                }
            if (!adopted) {
                Log.i(TAG, "Ignoring a write from a non-active BLE central")
                gattServer?.cancelConnection(device)
                return
            }
        }
        when (characteristicId) {
            GattProfile.CONTROL_CHARACTERISTIC_UUID.toString() -> handleControlWrite(device, value)
            GattProfile.CLIPBOARD_CHARACTERISTIC_UUID.toString() -> handleClipboardWrite(value)
        }
    }

    @Synchronized
    private fun handleClipboardWrite(value: ByteArray) {
        val cipher = receiveCipher ?: return
        val plaintext = clipboardDecoder.decode(value, cipher) ?: return
        handshakeNotifications.clear()
        markSessionEstablished("authenticated peer frame received")
        val tag = proximityId
        val request = proximityRequest(plaintext)
        when {
            BleUnlockReply.isRequest(plaintext) -> respondToUnlockProbe(plaintext)
            tag == null || request == null -> incomingChannel.trySend(plaintext)
            request == ProximityRequest.STOP -> proximityBeacon.stop()
            else ->
                proximityBeacon.start(
                    bluetoothManager.adapter?.bluetoothLeAdvertiser,
                    tag,
                    burst = request == ProximityRequest.BURST,
                )
        }
    }

    private fun respondToUnlockProbe(frame: ByteArray) {
        val session = sendCipher ?: return
        val pin = pinnedPeer
        if (pin == null || unlockReply?.isActive == true || proximityId == null) return
        unlockReply =
            CoroutineScope(Dispatchers.IO).launch {
                val keyguard = context.getSystemService(KeyguardManager::class.java)
                val power = context.getSystemService(PowerManager::class.java)
                val ready =
                    keyguard != null &&
                        keyguard.isDeviceSecure &&
                        !keyguard.isDeviceLocked &&
                        !keyguard.isKeyguardLocked &&
                        power?.isInteractive == true
                val trusted =
                    synchronized(this@BleGattServerManager) {
                        session === sendCipher &&
                            shouldRun &&
                            proximityId != null &&
                            pin.contentEquals(remoteStaticPublicKey)
                    }
                val secureAndStarted =
                    keyguard?.isDeviceSecure == true &&
                        context.getSystemService(UserManager::class.java)?.isUserUnlocked == true
                val reply = BleUnlockReply.create(frame, trusted, ready, secureAndStarted) ?: return@launch
                sendOn(clipboardCharacteristic, reply, session)
            }
    }

    @Synchronized
    private fun markSessionEstablished(source: String) {
        if (connectedDevice == null || sendCipher == null || receiveCipher == null) return
        if (connectionState.value == ConnectionState.CONNECTED) return
        Log.i(TAG, "BLE session established: $source")
        connectionState.value = ConnectionState.CONNECTED
    }

    private fun newCccd(): BluetoothGattDescriptor =
        BluetoothGattDescriptor(
            GattProfile.CLIENT_CHARACTERISTIC_CONFIG_UUID,
            BluetoothGattDescriptor.PERMISSION_READ or BluetoothGattDescriptor.PERMISSION_WRITE,
        )
}

private data class BleHandshakeResponse(
    val message: ByteArray,
    val session: SkeinLinkNoiseSession?,
)

internal class BleHandshakeNotificationTracker {
    private val pending = ArrayDeque<Boolean>()

    @Synchronized
    fun enqueued(completesSession: Boolean) {
        pending.addLast(completesSession)
    }

    @Synchronized
    fun completed(): Boolean? = if (pending.isEmpty()) null else pending.removeFirst()

    @Synchronized
    fun clear() {
        pending.clear()
    }
}

private class BleHandshakeResponder(
    private val context: Context,
    private val expectedPeerKey: ByteArray?,
) {
    private var responder: SkeinLinkNoiseResponder? = null

    fun receive(value: ByteArray): BleHandshakeResponse? =
        try {
            val active = responder
            if (active == null) {
                val created =
                    SkeinLinkNoiseResponder(
                        localStatic = BleStaticIdentity.getOrCreate(context),
                        domain = SessionDomain.BLE_V2,
                        expectedRemoteStaticPublicKey = expectedPeerKey ?: BlePeerIdentity.pinnedPublicKey(context),
                    )
                responder = created
                BleHandshakeResponse(created.receiveMessageOne(value), null)
            } else {
                val finished = active.receiveMessageThree(value)
                if (expectedPeerKey ==
                    null
                ) {
                    BlePeerIdentity.verifyOrEnroll(context, finished.session.remoteStaticPublicKey)
                }
                responder = null
                BleHandshakeResponse(finished.message, finished.session)
            }
        } catch (
            @Suppress("TooGenericExceptionCaught") e: Exception,
        ) {
            Log.w(TAG, "Rejecting BLE Noise handshake", e)
            responder = null
            null
        }

    fun reset() {
        responder = null
    }
}


private class ClipboardFrameDecoder {
    private val reassembler = BleFrameReassembler()

    fun reset() {
        reassembler.reset()
    }

    fun decode(
        value: ByteArray,
        cipher: BleSessionCipher,
    ): ByteArray? =
        decodeFrameOrNull(value)?.let { frame ->
            reassembler.accept(frame)?.let { ciphertext -> decryptOrNull(cipher, ciphertext) }
        }

    private fun decodeFrameOrNull(value: ByteArray): Frame? =
        try {
            BleFrameCodec.decode(value)
        } catch (e: IllegalArgumentException) {
            Log.w(TAG, "Malformed BLE frame chunk", e)
            null
        }

    private fun decryptOrNull(
        cipher: BleSessionCipher,
        ciphertext: ByteArray,
    ): ByteArray? =
        try {
            cipher.decrypt(ciphertext)
        } catch (e: BleCiphertextRejected) {
            Log.w(TAG, "Dropping BLE frame that failed authentication", e)
            null
        }
}

internal class PreparedWriteBuffer(
    private val maximumValueSize: Int = 16 * 1024 * 1024,
) {
    private val values = mutableMapOf<String, MutableMap<String, ByteArray>>()

    fun append(
        deviceId: String,
        characteristicId: String,
        offset: Int,
        value: ByteArray,
    ): Boolean {
        val byCharacteristic = values.getOrPut(deviceId) { mutableMapOf() }
        val current = byCharacteristic[characteristicId] ?: ByteArray(0)
        val accepted = offset == current.size && current.size + value.size <= maximumValueSize
        if (accepted) {
            byCharacteristic[characteristicId] = current + value
        } else {
            values.remove(deviceId)
        }
        return accepted
    }

    fun take(deviceId: String): Map<String, ByteArray> = values.remove(deviceId).orEmpty()

    fun clear() {
        values.clear()
    }
}
