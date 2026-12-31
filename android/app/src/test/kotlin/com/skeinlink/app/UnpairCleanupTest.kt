package com.skeinlink.app

import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.PairedDeviceStore
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class UnpairCleanupTest {
    @Test
    fun `paired record and UI are cleared before fallible cleanup continues`() =
        runTest {
            val events = mutableListOf<String>()
            val failures = mutableListOf<String>()
            val store = RecordingStore(events)

            unpairAndCleanup(
                store = store,
                onDeviceCleared = { events += "ui" },
                cleanupSteps =
                    listOf(
                        UnpairCleanupStep("broken") {
                            events += "broken"
                            error("cleanup failed")
                        },
                        UnpairCleanupStep("remaining") { events += "remaining" },
                    ),
                onCleanupFailure = { name, _ -> failures += name },
            )

            assertEquals(listOf("store", "ui", "broken", "remaining"), events)
            assertEquals(listOf("broken"), failures)
            assertTrue(store.cleared)
        }

    @Test
    fun `cancellation is not swallowed as a cleanup failure`() =
        runTest {
            val store = RecordingStore(mutableListOf())
            var failureWasReported = false
            var remainingStepRan = false
            var cancellationWasThrown = false

            try {
                unpairAndCleanup(
                    store = store,
                    onDeviceCleared = {},
                    cleanupSteps =
                        listOf(
                            UnpairCleanupStep("cancelled") { throw CancellationException("stop") },
                            UnpairCleanupStep("remaining") { remainingStepRan = true },
                        ),
                    onCleanupFailure = { _, _ -> failureWasReported = true },
                )
            } catch (_: CancellationException) {
                cancellationWasThrown = true
            }

            assertTrue(cancellationWasThrown)
            assertEquals(false, failureWasReported)
            assertEquals(false, remainingStepRan)
        }

    @Test
    fun `peer unpair sender is available only for its registered session`() =
        runTest {
            var sends = 0
            val registration =
                PeerUnpairChannel.attach {
                    sends += 1
                    true
                }

            try {
                assertTrue(PeerUnpairChannel.notifyPeer())
                assertEquals(1, sends)
            } finally {
                PeerUnpairChannel.detach(registration)
            }

            assertFalse(PeerUnpairChannel.notifyPeer())
        }
}

private class RecordingStore(
    private val events: MutableList<String>,
) : PairedDeviceStore {
    var cleared: Boolean = false
        private set

    override suspend fun save(device: DeviceInfo) = Unit

    override suspend fun load(): DeviceInfo? = null

    override suspend fun clear() {
        events += "store"
        cleared = true
    }
}
