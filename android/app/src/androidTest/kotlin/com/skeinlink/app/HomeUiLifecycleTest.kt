package com.skeinlink.app

import android.content.Intent
import android.os.SystemClock
import android.view.WindowManager
import androidx.activity.compose.setContent
import androidx.compose.material3.Text
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.lifecycle.Lifecycle
import androidx.test.platform.app.InstrumentationRegistry
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.ConnectionStateHolder
import com.skeinlink.core.transport.PeerBatteryHolder
import com.skeinlink.features.clipboard.history.ClipboardHistoryRepository
import com.skeinlink.features.clipboard.history.ClipboardSource
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference

class HomeUiLifecycleTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private val connection = ConnectionStateHolder.current as MutableStateFlow<ConnectionState>
    private val battery = PeerBatteryHolder.current as MutableStateFlow<Int?>
    private val charging = PeerBatteryHolder.charging as MutableStateFlow<Boolean?>

    @Test
    fun legacyUiKeepsItsSubscriptionWhileActivityIsStopped() {
        assumeTrue(context.packageName.endsWith(".uitest"))
        val activity = startActivity()
        val composed = AtomicBoolean(false)
        try {
            instrumentation.runOnMainSync {
                activity.setContent {
                    val state by connection.collectAsState()
                    DisposableEffect(Unit) {
                        composed.set(true)
                        onDispose { composed.set(false) }
                    }
                    Text(state.name)
                }
            }
            await { connection.subscriptionCount.value == 1 && composed.get() }
            stop(activity)
            assertTrue("Composition must survive stop", composed.get())
            assertEquals(1, connection.subscriptionCount.value)
        } finally {
            instrumentation.runOnMainSync { activity.finish() }
            await { connection.subscriptionCount.value == 0 }
        }
    }

    @Test
    fun homeStopsOnlyUiSubscriptionsAndResumesLatestHistoryWithoutDuplicates() {
        assumeTrue(context.packageName.endsWith(".uitest"))
        var activity = startActivity()
        val composed = AtomicBoolean(false)
        val snapshot = AtomicReference<HomeSnapshot?>()
        val backgroundState = AtomicReference<ConnectionState?>()
        val backgroundScope = CoroutineScope(Dispatchers.Default)
        backgroundScope.launch { connection.collect { backgroundState.set(it) } }
        try {
            renderHome(activity, composed, snapshot)
            awaitSubscribers(ui = true)
            await { snapshot.get() != null }
            val history = ClipboardHistoryRepository.getInstance(context)
            repeat(3) { cycle ->
                stop(activity)
                awaitSubscribers(ui = false)
                assertTrue("Stopped composition was disposed", composed.get())
                val stoppedSnapshot = snapshot.get()
                val level = 40 + cycle
                val state = if (cycle % 2 == 0) ConnectionState.CONNECTED else ConnectionState.DISCONNECTED
                PeerBatteryHolder.set(level, cycle % 2 == 0)
                ConnectionStateHolder.set(state)
                runBlocking {
                    history.addEntry("lifecycle-$cycle", ClipboardSource.REMOTE)
                    assertTrue(history.history.first().any { it.text == "lifecycle-$cycle" })
                }
                await { backgroundState.get() == state }
                assertEquals("Stopped UI recomposed", stoppedSnapshot, snapshot.get())
                resume()
                awaitSubscribers(ui = true)
                await {
                    val value = snapshot.get()
                    value?.battery == level &&
                        value.connection == state &&
                        "lifecycle-$cycle" in value.entries
                }
            }
            val monitor = instrumentation.addMonitor(MainActivity::class.java.name, null, false)
            val previous = activity
            try {
                instrumentation.runOnMainSync { previous.recreate() }
                activity = requireNotNull(instrumentation.waitForMonitorWithTimeout(monitor, 5000)) as MainActivity
            } finally {
                instrumentation.removeMonitor(monitor)
            }
            await { previous.isDestroyed && !composed.get() }
            awaitSubscribers(ui = false)
            renderHome(activity, composed, snapshot)
            awaitSubscribers(ui = true)
            await { snapshot.get()?.entries?.size == 3 }
            assertEquals(42, snapshot.get()?.battery)
            assertEquals(ConnectionState.CONNECTED, snapshot.get()?.connection)
            assertEquals(
                3,
                snapshot
                    .get()
                    ?.entries
                    ?.distinct()
                    ?.size,
            )
        } finally {
            instrumentation.runOnMainSync { activity.finish() }
            backgroundScope.cancel()
            await { connection.subscriptionCount.value == 0 && battery.subscriptionCount.value == 0 }
        }
    }

    @Test
    fun foregroundReturnWakesReconnectWithoutReplacingActivity() {
        assumeTrue(context.packageName.endsWith(".uitest"))
        val activity = startActivity()
        try {
            stop(activity)
            val stoppedRevision = ConnectionReconnectRequests.signal.requests.value
            resume()
            await { activity.lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED) }
            await { ConnectionReconnectRequests.signal.requests.value > stoppedRevision }
            assertTrue("Foreground return replaced or destroyed the Activity", !activity.isDestroyed)
        } finally {
            instrumentation.runOnMainSync { activity.finish() }
        }
    }

    private fun renderHome(
        activity: MainActivity,
        composed: AtomicBoolean,
        snapshot: AtomicReference<HomeSnapshot?>,
    ) {
        instrumentation.runOnMainSync {
            activity.setContent {
                val data = rememberHomeScreenData(context)
                DisposableEffect(Unit) {
                    composed.set(true)
                    onDispose { composed.set(false) }
                }
                SideEffect {
                    snapshot.set(
                        HomeSnapshot(data.connectionState, data.peerBatteryLevel, data.historyEntries.map { it.text }),
                    )
                }
                Text("${data.connectionState} / ${data.peerBatteryLevel} / ${data.historyEntries.size}")
            }
        }
    }

    private fun awaitSubscribers(ui: Boolean) {
        await {
            connection.subscriptionCount.value == (if (ui) 2 else 1) &&
                battery.subscriptionCount.value == (if (ui) 1 else 0) &&
                charging.subscriptionCount.value == (if (ui) 1 else 0)
        }
    }

    private fun startActivity(): MainActivity =
        (instrumentation.startActivitySync(intent()) as MainActivity).also { activity ->
            instrumentation.runOnMainSync {
                activity.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            }
        }

    private fun intent() =
        Intent(context, MainActivity::class.java).addFlags(
            Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_REORDER_TO_FRONT,
        )

    private fun stop(activity: MainActivity) {
        instrumentation.runOnMainSync { assertTrue(activity.moveTaskToBack(true)) }
        await { !activity.lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED) }
    }

    private fun resume() {
        context.startActivity(intent())
    }

    private fun await(condition: () -> Boolean) {
        val deadline = SystemClock.uptimeMillis() + 5000
        while (!condition() && SystemClock.uptimeMillis() < deadline) SystemClock.sleep(25)
        assertTrue("Lifecycle condition timed out", condition())
    }

    private data class HomeSnapshot(
        val connection: ConnectionState,
        val battery: Int?,
        val entries: List<String>,
    )
}
