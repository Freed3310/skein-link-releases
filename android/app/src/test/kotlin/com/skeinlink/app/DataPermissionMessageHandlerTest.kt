package com.skeinlink.app

import android.app.Application
import android.content.ComponentName
import androidx.test.core.app.ApplicationProvider
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.Transport
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.TransportQuality
import com.skeinlink.core.transport.TransportRouter
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.emptyFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
class DataPermissionMessageHandlerTest {
    private object Desktop : Transport {
        override val kind = TransportKind.LAN
        override val maxPayload = Int.MAX_VALUE
        override val quality = TransportQuality.GOOD
        override val connectionState = MutableStateFlow(ConnectionState.CONNECTED)
        override val incoming = emptyFlow<ByteArray>()

        override suspend fun send(
            frame: ByteArray,
            deliveryPolicy: DeliveryPolicy,
        ): Unit = error("Opening permissions does not send data")
    }

    @Test
    fun `desktop requests target the permissions sheet on every click`() =
        runTest {
            val app = ApplicationProvider.getApplicationContext<Application>()
            val handler = DataPermissionMessageHandler(app)
            val router = TransportRouter(listOf(Desktop))
            repeat(2) {
                assertTrue(handler.handle(Message.OpenAppSettings, router, Mutex()))
                val intent = shadowOf(app).nextStartedActivity
                assertEquals(ComponentName(app, MainActivity::class.java), intent.component)
                assertEquals(MainActivity.ACTION_OPEN_PERMISSIONS, intent.action)
            }
        }
}
