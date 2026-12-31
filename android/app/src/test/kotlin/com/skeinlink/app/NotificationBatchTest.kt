package com.skeinlink.app

import android.app.Application
import androidx.test.core.app.ApplicationProvider
import com.skeinlink.features.notifications.NotificationMirrorSettings
import com.skeinlink.features.notifications.NotificationMirrorSettingsStore
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
class NotificationBatchTest {
    @Test
    fun `disable all preserves exclusions and lets one app opt back in`() =
        runBlocking {
            val store = NotificationMirrorSettingsStore.getInstance(ApplicationProvider.getApplicationContext())
            store.replace(NotificationMirrorSettings(true, setOf("previous")))
            store.setPackagesAllowed(setOf("a", "b"), false)
            assertEquals(NotificationMirrorSettings(true, setOf("a", "b", "previous")), store.settings.first())
            store.setPackageAllowed("b", true)
            assertEquals(NotificationMirrorSettings(true, setOf("a", "previous")), store.settings.first())
            store.setPackagesAllowed(setOf("a", "b"), true)
            assertEquals(NotificationMirrorSettings(true, setOf("previous")), store.settings.first())
        }
}
