package com.skeinlink.app

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class ConnectedTicksTest {
    @Test
    fun `offline heartbeat does not wake for ten minutes`() =
        runTest {
            val online = MutableStateFlow(false)
            var heartbeats = 0
            backgroundScope.launch { connectedTicks(online, 5000).collect { heartbeats++ } }
            runCurrent()
            advanceTimeBy(600000)
            runCurrent()
            assertEquals(0, heartbeats)
            online.value = true
            runCurrent()
            advanceTimeBy(30000)
            runCurrent()
            assertEquals(6, heartbeats)
        }

    @Test
    fun `disconnect cancels pending tick and resume starts one fresh timer`() =
        runTest {
            val online = MutableStateFlow(true)
            var ticks = 0
            backgroundScope.launch { connectedTicks(online, 5000).collect { ticks++ } }
            runCurrent()
            advanceTimeBy(4000)
            online.value = false
            runCurrent()
            advanceTimeBy(60000)
            assertEquals(0, ticks)
            online.value = true
            runCurrent()
            online.value = true
            advanceTimeBy(4999)
            runCurrent()
            assertEquals(0, ticks)
            advanceTimeBy(1)
            runCurrent()
            assertEquals(1, ticks)
            advanceTimeBy(5000)
            runCurrent()
            assertEquals(2, ticks)
        }
}
