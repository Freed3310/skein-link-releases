package com.skeinlink.app

import android.content.Intent
import android.graphics.Rect
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import android.view.WindowManager
import android.view.accessibility.AccessibilityNodeInfo
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBars
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import com.skeinlink.features.files.FileTransferDirection
import com.skeinlink.features.files.FileTransferItem
import com.skeinlink.features.files.FileTransferState
import com.skeinlink.features.files.isUnfinished
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test

class FileHistoryClearScreenTest {
    @Test
    fun clearRemovesTerminalRowAndKeepsWaitingRowWithoutOpeningSheet() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        assumeTrue(context.packageName.endsWith(".uitest"))
        val activity =
            instrumentation.startActivitySync(
                Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            ) as MainActivity
        val entries =
            mutableStateOf(
                listOf(item("done", FileTransferState.COMPLETED), item("waiting", FileTransferState.WAITING)),
            )
        try {
            instrumentation.runOnMainSync {
                activity.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                activity.setContent {
                    HomeDesignTheme {
                        Box(
                            Modifier
                                .fillMaxSize()
                                .padding(
                                    WindowInsets.statusBars.asPaddingValues(),
                                ).padding(horizontal = 20.dp),
                        ) {
                            HomeFilesOverview("Mac", entries.value, {}, 96.dp, {}, onClear = {
                                entries.value = entries.value.filter { it.state.isUnfinished }
                            })
                        }
                    }
                }
            }
            instrumentation.waitForIdleSync()
            val label = activity.getString(R.string.home_files_clear)
            val deadline = SystemClock.uptimeMillis() + 5000
            var bounds: Rect? = null
            while (bounds == null && SystemClock.uptimeMillis() < deadline) {
                val node =
                    findText(instrumentation.uiAutomation.rootInActiveWindow, label)
                if (node != null) bounds = Rect().also(node::getBoundsInScreen) else SystemClock.sleep(50)
            }
            val target = requireNotNull(bounds) { "Clear button missing" }
            assertTrue(target.centerX() > context.resources.displayMetrics.widthPixels / 2)
            val down = SystemClock.uptimeMillis()
            for (action in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) {
                val event =
                    MotionEvent.obtain(
                        down,
                        SystemClock.uptimeMillis(),
                        action,
                        target.centerX().toFloat(),
                        target.centerY().toFloat(),
                        0,
                    )
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                try {
                    assertTrue(instrumentation.uiAutomation.injectInputEvent(event, true))
                } finally {
                    event.recycle()
                }
            }
            val cleared = SystemClock.uptimeMillis() + 5000
            while (entries.value.size != 1 && SystemClock.uptimeMillis() < cleared) SystemClock.sleep(50)
            instrumentation.waitForIdleSync()
            assertEquals(listOf("waiting"), entries.value.map { it.id })
            assertTrue(findText(instrumentation.uiAutomation.rootInActiveWindow, label) != null)
        } finally {
            instrumentation.runOnMainSync { activity.finish() }
        }
    }

    private fun findText(
        node: AccessibilityNodeInfo?,
        label: String,
    ): AccessibilityNodeInfo? {
        if (node == null) return null
        if (node.text?.toString() == label) return node
        for (index in 0 until node.childCount) {
            findText(node.getChild(index), label)?.let { return it }
        }
        return null
    }

    private fun item(
        id: String,
        state: FileTransferState,
    ) = FileTransferItem(
        id,
        "$id.txt",
        "text/plain",
        42,
        FileTransferDirection.SENT,
        "Mac",
        0f,
        state,
        System.currentTimeMillis(),
    )
}
