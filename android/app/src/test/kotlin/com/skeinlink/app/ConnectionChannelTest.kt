package com.skeinlink.app

import android.app.Application
import android.app.NotificationManager
import android.content.Intent
import android.provider.Settings
import androidx.test.core.app.ApplicationProvider
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
class ConnectionChannelTest {
    @Test
    fun `visibility settings target only the persistent notification`() {
        val app = ApplicationProvider.getApplicationContext<Application>()
        val manager = app.getSystemService(NotificationManager::class.java)
        val intent = app.connectionNotificationSettings()
        assertEquals(Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS, intent.action)
        assertEquals(app.packageName, intent.getStringExtra(Settings.EXTRA_APP_PACKAGE))
        val channel = intent.getStringExtra(Settings.EXTRA_CHANNEL_ID)
        assertEquals("connection_v2", channel)
        assertEquals(NotificationManager.IMPORTANCE_LOW, manager.getNotificationChannel(channel).importance)
        assertTrue(app.connectionNotificationEnabled())
        app.postPermissionsRequest(Intent(app, MainActivity::class.java))
        val request = manager.activeNotifications.single { it.id == PERMISSIONS_REQUEST_NOTIFICATION_ID }
        assertNotEquals(channel, request.notification.channelId)
    }
}
