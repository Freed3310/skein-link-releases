package com.skeinlink.app

import android.app.AppOpsManager
import android.app.Application
import android.app.KeyguardManager
import android.content.Context
import android.os.Looper
import android.os.PowerManager
import android.os.Process
import androidx.test.core.app.ApplicationProvider
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
class PreauthorizedProjectionRequestTest {
    private val context: Context = ApplicationProvider.getApplicationContext()

    private fun grant(mode: Int) {
        shadowOf(context.getSystemService(AppOpsManager::class.java))
            .setMode("android:project_media", Process.myUid(), context.packageName, mode)
    }

    @Test fun `only explicit grant for this package permits capture`() {
        listOf(AppOpsManager.MODE_DEFAULT, AppOpsManager.MODE_IGNORED, AppOpsManager.MODE_ERRORED)
            .forEach { mode ->
                grant(mode)
                assertFalse(PreauthorizedProjectionRequest.allowed(context))
            }
        grant(AppOpsManager.MODE_ALLOWED)
        assertTrue(PreauthorizedProjectionRequest.allowed(context))
    }

    @Test fun `pregrant remains valid at lockscreen without unlocking the phone`() {
        grant(AppOpsManager.MODE_ALLOWED)
        shadowOf(context.getSystemService(KeyguardManager::class.java)).setKeyguardLocked(true)
        shadowOf(context.getSystemService(PowerManager::class.java)).setIsInteractive(false)
        assertTrue(PreauthorizedProjectionRequest.allowed(context))
        assertTrue(context.getSystemService(KeyguardManager::class.java).isKeyguardLocked)
    }

    @Test fun `missing grant falls back to the normal request`() {
        grant(AppOpsManager.MODE_IGNORED)
        var notifications = 0
        PreauthorizedProjectionRequest.start(context) { notifications++ }
        shadowOf(Looper.getMainLooper()).idle()
        assertEquals(1, notifications)
    }

    @Test fun `duplicate requests with no bound service fall back only once`() {
        grant(AppOpsManager.MODE_ALLOWED)
        var notifications = 0
        repeat(2) { PreauthorizedProjectionRequest.start(context) { notifications++ } }
        shadowOf(Looper.getMainLooper()).idle()
        assertEquals(1, notifications)
    }
}
