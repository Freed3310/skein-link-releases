package com.skeinlink.features.pairing

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class LocalDeviceIdentityTest {
    private val context: Context = ApplicationProvider.getApplicationContext()

    @Before
    fun clearIdentity() {
        runBlocking { LocalDeviceIdentity.clearForTesting(context) }
    }

    @Test
    fun `concurrent first callers all receive the same persisted id`() =
        runBlocking {
            val generated = AtomicInteger()
            val identities =
                List(32) {
                    LocalDeviceIdentity(context) { "generated-${generated.incrementAndGet()}" }
                }

            val results =
                identities
                    .map { identity ->
                        async(Dispatchers.Default) { identity.getOrCreateId() }
                    }.awaitAll()

            assertEquals(setOf("generated-1"), results.toSet())
            assertEquals(1, generated.get())
        }
}
