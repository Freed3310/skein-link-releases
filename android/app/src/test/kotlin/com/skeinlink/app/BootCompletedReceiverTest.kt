package com.skeinlink.app

import android.content.Context
import android.content.Intent
import android.provider.Settings
import androidx.test.core.app.ApplicationProvider
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.features.pairing.PairedDeviceDataStore
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class BootCompletedReceiverTest {
    private val context = ApplicationProvider.getApplicationContext<Context>()

    @Before
    fun setBootCount() {
        Settings.Global.putInt(context.contentResolver, Settings.Global.BOOT_COUNT, 8)
    }

    @Test
    fun `boot broadcast after a stopped connection does not restore it in the same boot`() =
        runTest {
            val store = PairedDeviceDataStore(context)
            store.save(DeviceInfo("mac", "My Mac", DeviceType.MAC, "127.0.0.1", 1234, "fingerprint", 1, 1, false))
            try {
                ConnectionService.start(context, "My Mac")
                val application = shadowOf(context as android.app.Application)
                assertEquals(ConnectionService::class.java.name, application.nextStartedService.component?.className)

                BootCompletedReceiver.restorePairedConnection(context)
                assertNull(application.nextStartedService)
            } finally {
                store.clear()
            }
        }

    @Test
    fun `duplicate boot delivery is ignored but a new boot restores the connection`() =
        runTest {
            val store = PairedDeviceDataStore(context)
            store.save(DeviceInfo("mac", "My Mac", DeviceType.MAC, "127.0.0.1", 1234, "fingerprint", 1, 1, false))
            try {
                val application = shadowOf(context as android.app.Application)
                BootCompletedReceiver.restorePairedConnection(context)
                assertEquals(ConnectionService::class.java.name, application.nextStartedService.component?.className)
                BootCompletedReceiver.restorePairedConnection(context)
                assertNull(application.nextStartedService)

                Settings.Global.putInt(context.contentResolver, Settings.Global.BOOT_COUNT, 9)
                BootCompletedReceiver.restorePairedConnection(context)
                assertEquals(ConnectionService::class.java.name, application.nextStartedService.component?.className)
                assertNull(application.nextStartedService)
            } finally {
                store.clear()
            }
        }

    @Test
    fun `explicit connection start is still allowed after a stop in the same boot`() {
        val application = shadowOf(context as android.app.Application)
        ConnectionService.start(context, "My Mac")
        assertEquals(ConnectionService::class.java.name, application.nextStartedService.component?.className)
        ConnectionService.start(context, "My Mac")
        assertEquals(ConnectionService::class.java.name, application.nextStartedService.component?.className)
        assertNull(application.nextStartedService)
    }

    @Test
    fun `unknown boot count blocks automatic restore but permits explicit start`() =
        runTest {
            val store = PairedDeviceDataStore(context)
            store.save(DeviceInfo("mac", "My Mac", DeviceType.MAC, "127.0.0.1", 1234, "fingerprint", 1, 1, false))
            try {
                Settings.Global.putString(context.contentResolver, Settings.Global.BOOT_COUNT, null)
                val application = shadowOf(context as android.app.Application)
                BootCompletedReceiver.restorePairedConnection(context)
                assertNull(application.nextStartedService)
                ConnectionService.start(context, "My Mac")
                assertEquals(ConnectionService::class.java.name, application.nextStartedService.component?.className)
            } finally {
                store.clear()
            }
        }

    @Test
    fun `boot restores only the paired connection service without launching UI`() =
        runTest {
            val store = PairedDeviceDataStore(context)
            store.save(DeviceInfo("mac", "My Mac", DeviceType.MAC, "127.0.0.1", 1234, "fingerprint", 1, 1, false))
            try {
                BootCompletedReceiver.restorePairedConnection(context)
                val application = shadowOf(context as android.app.Application)
                val started = application.nextStartedService
                assertEquals(ConnectionService::class.java.name, started.component?.className)
                assertNull(application.nextStartedService)
                assertNull(application.nextStartedActivity)
            } finally {
                store.clear()
            }
        }

    @Test
    fun `no connection service starts without a pairing or after unpair`() =
        runTest {
            PairedDeviceDataStore(context).clear()
            BootCompletedReceiver.restorePairedConnection(context)
            assertNull(shadowOf(context as android.app.Application).nextStartedService)
        }

    @Test
    fun `unrelated broadcasts do not start anything`() {
        BootCompletedReceiver().onReceive(context, Intent(Intent.ACTION_SCREEN_ON))
        assertNull(shadowOf(context as android.app.Application).nextStartedService)
    }
}
