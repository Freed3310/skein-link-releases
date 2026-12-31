package com.skeinlink.app

import com.skeinlink.core.transport.ReconnectSignal
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.async
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class ReconnectSignalTest {
    @Test
    fun `one foreground event wakes all transport waiters`() =
        runTest {
            val signal = ReconnectSignal()
            val before = signal.requests.value
            val lan = async { signal.awaitChange(before, 60000) }
            val usb = async { signal.awaitChange(before, 30000) }
            val cloud = async { signal.awaitChange(before, 60000) }
            runCurrent()
            assertFalse(lan.isCompleted)
            signal.request()
            runCurrent()
            assertTrue(lan.await())
            assertTrue(usb.await())
            assertTrue(cloud.await())
        }

    @Test
    fun `event during connection attempt is not lost and bursts leave no backlog`() =
        runTest {
            val signal = ReconnectSignal()
            val beforeAttempt = signal.requests.value
            repeat(1000) { signal.request() }
            assertTrue(signal.awaitChange(beforeAttempt, 60000))
            val nextWait = async { signal.awaitChange(signal.requests.value, 30000) }
            runCurrent()
            advanceTimeBy(29999)
            runCurrent()
            assertFalse(nextWait.isCompleted)
            advanceTimeBy(1)
            runCurrent()
            assertFalse(nextWait.await())
        }

    @Test
    fun `cancelled transport wait does not consume wake event`() =
        runTest {
            val signal = ReconnectSignal()
            val before = signal.requests.value
            val stopped = async { signal.awaitChange(before, 60000) }
            runCurrent()
            stopped.cancel()
            signal.request()
            assertTrue(signal.awaitChange(before, 60000))
            assertTrue(stopped.isCancelled)
        }
}
