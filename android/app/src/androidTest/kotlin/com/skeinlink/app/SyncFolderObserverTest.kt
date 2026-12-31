@file:Suppress("INVISIBLE_MEMBER", "INVISIBLE_REFERENCE")

package com.skeinlink.app

import android.content.ContentValues
import android.net.Uri
import android.os.SystemClock
import androidx.test.platform.app.InstrumentationRegistry
import com.skeinlink.features.files.SyncFolderChangeObserver
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.util.concurrent.atomic.AtomicInteger

class SyncFolderObserverTest {
    private val context = InstrumentationRegistry.getInstrumentation().targetContext

    @Test
    fun notificationOutsideTreeUriHierarchyReachesObserverAndCloseUnregistersIt() {
        assumeTrue(context.packageName.endsWith(".uitest"))
        val calls = AtomicInteger()
        val authority = "com.skeinlink.sync.observer.test"
        val observer =
            SyncFolderChangeObserver(context.contentResolver, Uri.parse("content://$authority/tree/root")) {
                calls.incrementAndGet()
            }
        try {
            context.contentResolver.insert(Uri.parse("content://$authority/document/opaque-nested-id"), ContentValues())
            val deadline = SystemClock.uptimeMillis() + 5000
            while (calls.get() == 0 && SystemClock.uptimeMillis() < deadline) SystemClock.sleep(20)
            assertEquals(1, calls.get())
        } finally {
            observer.close()
        }
        context.contentResolver.insert(Uri.parse("content://$authority/document/another-id"), ContentValues())
        SystemClock.sleep(200)
        assertEquals(1, calls.get())
    }

    @Test
    fun providerRegistrationFailureIsOptionalAndDoesNotCrashWorkerSetup() {
        assumeTrue(context.packageName.endsWith(".uitest"))
        val calls = AtomicInteger()
        SyncFolderChangeObserver(
            context.contentResolver,
            Uri.parse("content://com.skeinlink.missing.provider/tree/root"),
        ) {
            calls.incrementAndGet()
        }.use { assertTrue(calls.get() == 0) }
    }
}
