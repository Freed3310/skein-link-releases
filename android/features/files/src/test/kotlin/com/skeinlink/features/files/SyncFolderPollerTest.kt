package com.skeinlink.features.files

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class SyncFolderPollerTest {
    @Test
    fun `idle scans back off to one minute`() =
        runTest {
            val times = mutableListOf<Long>()
            val changes = Channel<Unit>(Channel.CONFLATED)
            backgroundScope.launch {
                SyncFolderPoller().run(changes) {
                    times += testScheduler.currentTime
                    SyncFolderPass.IDLE
                }
            }
            advanceTimeBy(190_001)
            assertEquals(listOf(0L, 10_000L, 30_000L, 70_000L, 130_000L, 190_000L), times)
        }

    @Test
    fun `sent batches are drained quickly then back off again`() =
        runTest {
            val times = mutableListOf<Long>()
            val changes = Channel<Unit>(Channel.CONFLATED)
            backgroundScope.launch {
                SyncFolderPoller().run(changes) {
                    times += testScheduler.currentTime
                    if (times.size <= 2) SyncFolderPass.SENT else SyncFolderPass.IDLE
                }
            }
            advanceTimeBy(34_001)
            assertEquals(listOf(0L, 2_000L, 4_000L, 14_000L, 34_000L), times)
        }

    @Test
    fun `notification during scan is retained and burst is conflated`() =
        runTest {
            val times = mutableListOf<Long>()
            val changes = Channel<Unit>(Channel.CONFLATED)
            backgroundScope.launch {
                SyncFolderPoller().run(changes) {
                    times += testScheduler.currentTime
                    if (times.size == 1) {
                        repeat(1000) { changes.trySend(Unit) }
                        delay(500)
                    }
                    SyncFolderPass.IDLE
                }
            }
            advanceTimeBy(12_501)
            assertEquals(listOf(0L, 2_500L, 12_500L), times)
        }

    @Test
    fun `late notification cannot postpone full reconciliation deadline`() =
        runTest {
            val times = mutableListOf<Long>()
            val changes = Channel<Unit>(Channel.CONFLATED)
            backgroundScope.launch {
                SyncFolderPoller().run(changes) {
                    times += testScheduler.currentTime
                    SyncFolderPass.IDLE
                }
            }
            advanceTimeBy(129_000)
            changes.trySend(Unit)
            runCurrent()
            advanceTimeBy(1_001)
            assertEquals(130_000L, times.last())
        }

    @Test
    fun `notification does not bypass error backoff and success resets it`() =
        runTest {
            val times = mutableListOf<Long>()
            val changes = Channel<Unit>(Channel.CONFLATED)
            backgroundScope.launch {
                SyncFolderPoller().run(changes) {
                    times += testScheduler.currentTime
                    changes.trySend(Unit)
                    if (times.size == 4) SyncFolderPass.IDLE else SyncFolderPass.RETRY
                }
            }
            advanceTimeBy(142_001)
            assertEquals(listOf(0L, 10_000L, 30_000L, 70_000L, 72_000L, 82_000L, 102_000L, 142_000L), times)
        }

    @Test
    fun `cancellation stops waiting and pending notification cannot resurrect worker`() =
        runTest {
            var calls = 0
            val changes = Channel<Unit>(Channel.CONFLATED)
            val worker =
                backgroundScope.launch {
                    SyncFolderPoller().run(changes) {
                        calls++
                        SyncFolderPass.IDLE
                    }
                }
            runCurrent()
            worker.cancel()
            runCurrent()
            changes.trySend(Unit)
            advanceTimeBy(600_000)
            assertEquals(1, calls)
        }
}
