package com.skeinlink.features.pairing

import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.datastore.preferences.core.edit
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceInfoCodec
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.pairing.toHexBleKey
import com.skeinlink.core.pairing.toHexNonce
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.util.Base64

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class PairedDeviceDataStoreTest {
    @get:Rule val temporaryFolder = TemporaryFolder()

    private fun TestScope.newStore(): PairedDeviceDataStore {
        val file = temporaryFolder.newFolder().resolve("pairing.preferences_pb")
        return PairedDeviceDataStore(PreferenceDataStoreFactory.create(scope = backgroundScope) { file })
    }

    @Test
    fun `verified endpoint replaces stale QR endpoint`() =
        runTest {
            val store = newStore()
            store.save(device())

            store.updateEndpoint(
                device = device(),
                host = "192.168.0.68",
                port = 57_996,
                lastSeen = 42L,
            )

            assertEquals(
                device().copy(
                    host = "192.168.0.68",
                    port = 57_996,
                    lastSeen = 42L,
                ),
                store.load(),
            )
        }

    @Test
    fun `late endpoint update cannot recreate an unpaired device`() =
        runTest {
            val store = newStore()
            store.updateEndpoint(device(), "192.168.0.68", 57_996)

            assertNull(store.load())
        }

    @Test
    fun `migration preserves legacy selection and BLE key across reads`() =
        runTest {
            val file = temporaryFolder.newFolder().resolve("migration.preferences_pb")
            val legacyJob = SupervisorJob(backgroundScope.coroutineContext[Job])
            val legacyScope = CoroutineScope(backgroundScope.coroutineContext + legacyJob)
            val legacy = PreferenceDataStoreFactory.create(scope = legacyScope) { file }
            val encoded = Base64.getEncoder().encodeToString(DeviceInfoCodec.encode(device()))
            legacy.edit { it[LEGACY_PAIRING_KEY] = encoded }
            legacyJob.cancelAndJoin()
            val pin = ByteArray(32) { 5 }.toHexBleKey()
            val migrated =
                PreferenceDataStoreFactory.create(
                    migrations = listOf(PairingRegistryMigration { pin }),
                    scope = backgroundScope,
                ) { file }
            val registry = PairedDeviceDataStore(migrated).registry.first()

            assertEquals(device(), registry.activeMac?.device)
            assertEquals(pin, registry.activeMac?.x25519PublicKey)
            assertEquals(1L, registry.selectionRevision)
            assertNull(migrated.data.first()[LEGACY_PAIRING_KEY])
            assertEquals(registry, PairedDeviceDataStore(migrated).registry.first())
        }

    @Test
    fun `late endpoint from prior enrollment cannot overwrite a newly paired Mac with same id`() =
        runTest {
            val store = newStore()
            val old = device()
            store.save(old)
            store.clear()
            val fresh = old.copy(pairedAt = 100L, host = "192.168.0.20")
            store.save(fresh)
            store.updateEndpoint(old, "192.168.0.68", 57_996)

            assertEquals(fresh, store.load())
        }

    @Test
    fun `selecting among three Macs preserves enrollments and rejects a stale selection`() =
        runTest {
            val store = newStore()
            val macA = device()
            val macB = macA.copy(id = "mac-b", tlsFingerprint = "fingerprint-b")
            val macC = macA.copy(id = "mac-c", tlsFingerprint = "fingerprint-c")
            val pinB = ByteArray(32) { 2 }.toHexBleKey()
            val pinC = ByteArray(32) { 3 }.toHexBleKey()
            store.save(macA)
            val first = store.registry.first()
            val second = store.addConfirmed(first.selectionRevision, macB, pinB)
            val third = store.addConfirmed(second.selectionRevision, macC, pinC)
            assertEquals(macC, third.activeMac?.device)
            val returned = store.select(third.selectionRevision, macA.id)
            val stale = runCatching { store.select(third.selectionRevision, macB.id) }

            assertTrue(stale.exceptionOrNull() is IllegalStateException)
            assertEquals(returned, store.registry.first())
            assertEquals(macA, returned.activeMac?.device)
            assertEquals(listOf(macA, macB, macC), returned.macs.map { it.device })
            assertEquals(listOf(null, pinB, pinC), returned.macs.map { it.x25519PublicKey })
            assertEquals(returned, store.select(returned.selectionRevision, macA.id))
        }

    @Test
    fun `activation is recorded for the selected trust record and forgetting selects first remaining Mac`() =
        runTest {
            val store = newStore()
            val a = device()
            val b = a.copy(id = "mac-b")
            val key = ByteArray(32) { 2 }
            store.save(a)
            val prepared = store.addConfirmed(1, b, key.toHexBleKey(), ByteArray(32) { 3 }.toHexNonce())
            assertTrue(prepared.activeMac?.activationConfirmed == false)
            val active = store.confirmActivation(prepared.selectionRevision, b.id)
            assertTrue(active.activeMac?.activationConfirmed == true)
            val forgotten = store.forget(active.selectionRevision, b.id)
            assertEquals(a, forgotten.activeMac?.device)
            assertEquals(listOf(a), forgotten.macs.map { it.device })
            assertTrue(runCatching { store.confirmActivation(active.selectionRevision, b.id) }.isFailure)
            assertEquals(a, store.select(forgotten.selectionRevision, a.id).activeMac?.device)
        }

    @Test
    fun `forgetting an inactive Mac retains the selected session revision`() =
        runTest {
            val store = newStore()
            val macA = device()
            val macB = device().copy(id = "mac-b")
            val macC = device().copy(id = "mac-c")
            store.save(macA)
            store.addConfirmed(1, macB, null)
            val before = store.addConfirmed(2, macC, null)

            val forgotInactive = store.forget(before.selectionRevision, macB.id)
            assertEquals(before.selectionRevision, forgotInactive.selectionRevision)
            assertEquals(macC, forgotInactive.activeMac?.device)
            assertEquals(listOf(macA, macC), forgotInactive.macs.map { it.device })
            assertEquals(macA, store.forget(forgotInactive.selectionRevision, macC.id).activeMac?.device)
        }

    private fun device() =
        DeviceInfo(
            id = DEVICE_ID,
            name = "Mac",
            deviceType = DeviceType.MAC,
            host = "192.168.0.10",
            port = 58_011,
            tlsFingerprint = "fingerprint",
            pairedAt = 1L,
            lastSeen = 2L,
            isReachable = true,
        )

    private companion object {
        const val DEVICE_ID = "mac-id"
    }
}
