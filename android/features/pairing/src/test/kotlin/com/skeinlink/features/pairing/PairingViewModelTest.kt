package com.skeinlink.features.pairing

import com.skeinlink.core.pairing.CURRENT_PAIRING_PROTOCOL_VERSION
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.FINGERPRINT_SIZE_BYTES
import com.skeinlink.core.pairing.FingerprintFetcher
import com.skeinlink.core.pairing.PAIRING_NONCE_SIZE_BYTES
import com.skeinlink.core.pairing.PairedDeviceStore
import com.skeinlink.core.pairing.PairingPayload
import com.skeinlink.core.pairing.PairingPayloadCodec
import com.skeinlink.core.pairing.toHexFingerprint
import com.skeinlink.core.pairing.toHexNonce
import com.skeinlink.identity.LocalIdentityProvider
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class PairingViewModelTest {
    private companion object {
        const val TEST_NOW = 1_000_000L
    }

    private val dispatcher = StandardTestDispatcher()

    @Before
    fun setUp() {
        Dispatchers.setMain(dispatcher)
    }

    @After
    fun tearDown() {
        Dispatchers.resetMain()
    }

    private val macFingerprintBytes = ByteArray(FINGERPRINT_SIZE_BYTES) { (it + 1).toByte() }
    private val androidFingerprintBytes = ByteArray(FINGERPRINT_SIZE_BYTES) { (it + 33).toByte() }

    private fun payload(
        protocolVersion: Int = CURRENT_PAIRING_PROTOCOL_VERSION,
        expiresAt: Long = TEST_NOW + 60_000L,
    ) = PairingPayload(
        protocolVersion = protocolVersion,
        macDeviceId = "mac-1",
        macName = "MacBook Pro",
        macHost = "192.168.1.42",
        macPort = 53100,
        macCertFingerprint = macFingerprintBytes.toHexFingerprint(),
        pairingNonce = ByteArray(PAIRING_NONCE_SIZE_BYTES) { 1 }.toHexNonce(),
        expiresAt = expiresAt,
    )

    private fun viewModel(
        store: PairedDeviceStore = FakePairedDeviceStore(),
        fetcher: FingerprintFetcher = FakeFingerprintFetcher { macFingerprintBytes },
        identity: LocalIdentityProvider = FakeLocalIdentityProvider(androidFingerprintBytes),
        clock: () -> Long = { TEST_NOW },
    ) = PairingViewModel(
        store,
        fetcher,
        identity,
        backgroundDispatcher = dispatcher,
        clock = clock,
    )

    @Test
    fun `valid scan with matching fingerprint reaches Confirming with a 6-char code`() =
        runTest {
            val viewModel = viewModel()

            viewModel.onQrScanned(PairingPayloadCodec.encode(payload()))
            dispatcher.scheduler.advanceUntilIdle()

            val state = viewModel.state.value
            assertTrue(state is PairingUiState.Confirming)
            assertEquals(6, (state as PairingUiState.Confirming).code.length)
        }

    @Test
    fun `fingerprint mismatch fails instead of confirming`() =
        runTest {
            val viewModel = viewModel(fetcher = FakeFingerprintFetcher { ByteArray(FINGERPRINT_SIZE_BYTES) })

            viewModel.onQrScanned(PairingPayloadCodec.encode(payload()))
            dispatcher.scheduler.advanceUntilIdle()

            assertTrue(viewModel.state.value is PairingUiState.Failed)
        }

    @Test
    fun `expired payload fails without attempting a connection`() =
        runTest {
            var fetchAttempted = false
            val viewModel =
                viewModel(
                    fetcher =
                        FakeFingerprintFetcher {
                            fetchAttempted = true
                            macFingerprintBytes
                        },
                )

            viewModel.onQrScanned(PairingPayloadCodec.encode(payload(expiresAt = TEST_NOW)))
            dispatcher.scheduler.advanceUntilIdle()

            assertTrue(viewModel.state.value is PairingUiState.Failed)
            assertTrue("must not connect to an already-expired offer", !fetchAttempted)
        }

    @Test
    fun `unsupported protocol version fails without attempting a connection`() =
        runTest {
            var fetchAttempted = false
            val viewModel =
                viewModel(
                    fetcher =
                        FakeFingerprintFetcher {
                            fetchAttempted = true
                            macFingerprintBytes
                        },
                )

            viewModel.onQrScanned(PairingPayloadCodec.encode(payload(protocolVersion = 999)))
            dispatcher.scheduler.advanceUntilIdle()

            assertTrue(viewModel.state.value is PairingUiState.Failed)
            assertTrue(!fetchAttempted)
        }

    @Test
    fun `implausibly long-lived payload fails without attempting a connection`() =
        runTest {
            var fetchAttempted = false
            val viewModel =
                viewModel(
                    fetcher =
                        FakeFingerprintFetcher {
                            fetchAttempted = true
                            macFingerprintBytes
                        },
                )

            val payload = payload(expiresAt = TEST_NOW + com.skeinlink.core.pairing.MAX_PAIRING_OFFER_LIFETIME_MS + 1)
            viewModel.onQrScanned(PairingPayloadCodec.encode(payload))
            dispatcher.scheduler.advanceUntilIdle()

            assertTrue(viewModel.state.value is PairingUiState.Failed)
            assertTrue(!fetchAttempted)
        }

    @Test
    fun `onConfirm saves DeviceInfo and reaches Paired`() =
        runTest {
            val store = FakePairedDeviceStore()
            val viewModel = viewModel(store = store)
            viewModel.onQrScanned(PairingPayloadCodec.encode(payload()))
            dispatcher.scheduler.advanceUntilIdle()

            viewModel.onConfirm()
            dispatcher.scheduler.advanceUntilIdle()

            assertTrue(viewModel.state.value is PairingUiState.Paired)
            assertEquals("mac-1", store.saved?.id)
        }

    @Test
    fun `reject while save is suspended cancels it and cannot resurrect Paired`() =
        runTest {
            val saveStarted = CompletableDeferred<Unit>()
            val releaseSave = CompletableDeferred<Unit>()
            val store = GatedPairedDeviceStore(saveStarted, releaseSave)
            val viewModel = viewModel(store = store)
            viewModel.onQrScanned(PairingPayloadCodec.encode(payload()))
            dispatcher.scheduler.advanceUntilIdle()

            viewModel.onConfirm()
            dispatcher.scheduler.runCurrent()
            saveStarted.await()
            viewModel.onRejectOrRetry()
            releaseSave.complete(Unit)
            dispatcher.scheduler.advanceUntilIdle()

            assertEquals(PairingUiState.Scanning, viewModel.state.value)
            assertEquals(null, store.saved)
        }

    @Test
    fun `payload expiring during verification never reaches Confirming`() =
        runTest {
            var now = TEST_NOW
            val expiresAt = TEST_NOW + 1_000L
            val fingerprint = CompletableDeferred<ByteArray>()
            val viewModel =
                viewModel(
                    fetcher = FakeFingerprintFetcher { fingerprint.await() },
                    clock = { now },
                )
            viewModel.onQrScanned(PairingPayloadCodec.encode(payload(expiresAt = expiresAt)))
            dispatcher.scheduler.runCurrent()

            now = expiresAt
            fingerprint.complete(macFingerprintBytes)
            dispatcher.scheduler.advanceUntilIdle()

            assertTrue(viewModel.state.value is PairingUiState.Failed)
        }

    @Test
    fun `payload expiring while user checks SAS is not saved`() =
        runTest {
            var now = TEST_NOW
            val expiresAt = TEST_NOW + 1_000L
            val store = FakePairedDeviceStore()
            val viewModel = viewModel(store = store, clock = { now })
            viewModel.onQrScanned(PairingPayloadCodec.encode(payload(expiresAt = expiresAt)))
            dispatcher.scheduler.advanceUntilIdle()
            assertTrue(viewModel.state.value is PairingUiState.Confirming)

            now = expiresAt
            viewModel.onConfirm()
            dispatcher.scheduler.advanceUntilIdle()

            assertTrue(viewModel.state.value is PairingUiState.Failed)
            assertEquals(null, store.saved)
        }

    @Test
    fun `onRejectOrRetry cancels an in-flight verification and stays on Scanning`() =
        runTest {
            val gate = CompletableDeferred<ByteArray>()
            val viewModel = viewModel(fetcher = FakeFingerprintFetcher { gate.await() })

            viewModel.onQrScanned(PairingPayloadCodec.encode(payload()))
            dispatcher.scheduler.advanceUntilIdle()
            assertTrue("should be waiting on the fetch", viewModel.state.value is PairingUiState.Verifying)

            viewModel.onRejectOrRetry()
            assertEquals(PairingUiState.Scanning, viewModel.state.value)

            gate.complete(macFingerprintBytes)
            dispatcher.scheduler.advanceUntilIdle()

            assertEquals(PairingUiState.Scanning, viewModel.state.value)
        }

    @Test
    fun `completed pairing flow resets before the same Activity-scoped ViewModel is shown again`() =
        runTest {
            val viewModel = viewModel()
            viewModel.onQrScanned(PairingPayloadCodec.encode(payload()))
            dispatcher.scheduler.advanceUntilIdle()
            viewModel.onConfirm()
            dispatcher.scheduler.advanceUntilIdle()
            assertTrue(viewModel.state.value is PairingUiState.Paired)

            viewModel.onRejectOrRetry(onlyIfCompleted = true)

            assertEquals(PairingUiState.Scanning, viewModel.state.value)
        }
}

private class FakePairedDeviceStore : PairedDeviceStore {
    var saved: DeviceInfo? = null

    override suspend fun save(device: DeviceInfo) {
        saved = device
    }

    override suspend fun load(): DeviceInfo? = saved

    override suspend fun clear() {
        saved = null
    }
}

private class GatedPairedDeviceStore(
    private val saveStarted: CompletableDeferred<Unit>,
    private val releaseSave: CompletableDeferred<Unit>,
) : PairedDeviceStore {
    var saved: DeviceInfo? = null

    override suspend fun save(device: DeviceInfo) {
        saveStarted.complete(Unit)
        releaseSave.await()
        saved = device
    }

    override suspend fun load(): DeviceInfo? = saved

    override suspend fun clear() {
        saved = null
    }
}

private class FakeFingerprintFetcher(
    private val result: suspend () -> ByteArray,
) : FingerprintFetcher {
    override suspend fun fetchFingerprint(
        host: String,
        port: Int,
        timeoutMillis: Int,
    ): ByteArray = result()
}

private class FakeLocalIdentityProvider(
    private val fingerprint: ByteArray,
) : LocalIdentityProvider {
    override fun getCertificateFingerprint(): ByteArray = fingerprint
}
