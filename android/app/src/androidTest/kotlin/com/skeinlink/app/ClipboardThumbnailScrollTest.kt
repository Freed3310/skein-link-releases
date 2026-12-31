package com.skeinlink.app

import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Color
import android.os.SystemClock
import android.view.MotionEvent
import android.view.WindowManager
import androidx.activity.compose.setContent
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.mutableStateOf
import androidx.test.platform.app.InstrumentationRegistry
import com.skeinlink.features.clipboard.history.ClipboardHistoryContentType
import com.skeinlink.features.clipboard.history.ClipboardHistoryEntity
import com.skeinlink.features.clipboard.history.ClipboardSource
import com.skeinlink.features.clipboard.ui.ClipboardHistorySection
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.ByteArrayOutputStream

class ClipboardThumbnailScrollTest {
    private val instrumentation get() = InstrumentationRegistry.getInstrumentation()

    @Test
    fun imageRowsSurviveRepeatedScrollsAndMetadataUpdates() {
        val context = instrumentation.targetContext
        assumeTrue("Requires isolated releaseTest application", context.packageName.endsWith(".uitest"))
        val intent = Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        val activity = instrumentation.startActivitySync(intent) as MainActivity
        val entries = mutableStateOf(history())
        try {
            instrumentation.runOnMainSync {
                activity.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                activity.setContent {
                    MaterialTheme {
                        Surface {
                            ClipboardHistorySection(
                                entries = entries.value,
                                onEntryTapped = {},
                                onClearHistory = {},
                                onPinEntry = {},
                            )
                        }
                    }
                }
            }
            instrumentation.waitForIdleSync()
            awaitThumbnails()
            repeat(3) {
                repeat(3) { swipe(up = true) }
                awaitThumbnails()
                repeat(3) { swipe(up = false) }
                awaitThumbnails()
            }
            instrumentation.runOnMainSync {
                entries.value =
                    entries.value.map {
                        it.copy(
                            source = ClipboardSource.REMOTE,
                            createdAt = it.createdAt + 1,
                            imagePreview = it.imagePreview?.copyOf(),
                        )
                    }
            }
            instrumentation.waitForIdleSync()
            assertThumbnails()
        } finally {
            instrumentation.runOnMainSync { activity.finish() }
        }
    }

    private fun history(): List<ClipboardHistoryEntity> {
        val bitmap = Bitmap.createBitmap(160, 160, Bitmap.Config.ARGB_8888)
        bitmap.eraseColor(Color.rgb(240, 7, 170))
        val bytes =
            ByteArrayOutputStream().use { stream ->
                bitmap.compress(Bitmap.CompressFormat.PNG, 100, stream)
                stream.toByteArray()
            }
        bitmap.recycle()
        return List(24) { index ->
            ClipboardHistoryEntity(
                id = "fixture-image-$index",
                text = "fixture-content-$index",
                contentType = ClipboardHistoryContentType.IMAGE,
                imagePreview = bytes.copyOf(),
                imageFileName = null,
                imageMimeType = "image/png",
                source = ClipboardSource.LOCAL,
                createdAt = System.currentTimeMillis() - index * 60_000L,
                originDeviceId = null,
                eventId = null,
            )
        }
    }

    private fun awaitThumbnails() {
        val deadline = SystemClock.uptimeMillis() + 5_000
        while (coloredPixels() < 500 && SystemClock.uptimeMillis() < deadline) SystemClock.sleep(50)
        assertThumbnails()
    }

    private fun assertThumbnails() = assertTrue("Decoded thumbnail pixels disappeared", coloredPixels() >= 500)

    private fun coloredPixels(): Int {
        val screenshot = requireNotNull(instrumentation.uiAutomation.takeScreenshot())
        return try {
            val pixels = IntArray(screenshot.width * screenshot.height)
            screenshot.getPixels(pixels, 0, screenshot.width, 0, 0, screenshot.width, screenshot.height)
            pixels.count { Color.red(it) > 220 && Color.green(it) < 30 && Color.blue(it) in 150..190 }
        } finally {
            screenshot.recycle()
        }
    }

    private fun swipe(up: Boolean) {
        val size = instrumentation.targetContext.resources.displayMetrics
        val x = size.widthPixels * 0.5f
        val start = size.heightPixels * if (up) 0.8f else 0.25f
        val end = size.heightPixels * if (up) 0.25f else 0.8f
        val downTime = SystemClock.uptimeMillis()

        fun send(
            action: Int,
            y: Float,
        ) {
            val event = MotionEvent.obtain(downTime, SystemClock.uptimeMillis(), action, x, y, 0)
            try {
                instrumentation.uiAutomation.injectInputEvent(event, true)
            } finally {
                event.recycle()
            }
        }
        send(MotionEvent.ACTION_DOWN, start)
        for (step in 1..12) {
            SystemClock.sleep(25)
            send(MotionEvent.ACTION_MOVE, start + (end - start) * step / 12)
        }
        send(MotionEvent.ACTION_UP, end)
        instrumentation.waitForIdleSync()
    }
}
