package com.skeinlink.features.clipboard

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import androidx.test.core.app.ApplicationProvider
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowLooper

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ClipboardCoordinatorTest {
    private val context: Context = ApplicationProvider.getApplicationContext()

    @Test
    fun `applyRemoteText suppresses exactly the callback it causes`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }

            coordinator.applyRemoteText("from Mac")
            ShadowLooper.idleMainLooper()

            assertTrue(coordinator.isRecentRemoteWrite())

            val clipboard = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            assertTrue(
                clipboard.primaryClip
                    ?.description
                    ?.extras
                    ?.getBoolean("android.content.extra.IS_REMOTE_DEVICE") == true,
            )
            assertTrue("remote apply must not surface as a local change", observed.isEmpty())
        }

    @Test
    fun `duplicate OS callback for one remote write is also suppressed`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }

            coordinator.applyRemoteText("from Mac")
            ShadowLooper.idleMainLooper()
            val clipboard = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            clipboard.setPrimaryClip(checkNotNull(clipboard.primaryClip))
            ShadowLooper.idleMainLooper()

            assertTrue("every callback for the tagged remote clip must be suppressed", observed.isEmpty())
        }

    @Test
    fun `two rapid remote writes suppress both callbacks`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }

            coordinator.applyRemoteText("remote one")
            coordinator.applyRemoteText("remote two")
            ShadowLooper.idleMainLooper()

            assertTrue("neither remote write may echo as a local change", observed.isEmpty())
        }

    @Test
    fun `applyRemoteImage exposes exact bytes through a non-echoing content URI`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<LocalClipboardChange>()
            coordinator.observeLocalChanges(observed::add)
            val image = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x01)

            coordinator.applyRemoteImage(image, "image/png")
            ShadowLooper.idleMainLooper()

            val clipboard = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            val uri = checkNotNull(clipboard.primaryClip?.getItemAt(0)?.uri)
            val actual = context.contentResolver.openInputStream(uri)?.use { it.readBytes() }
            assertArrayEquals(image, actual)
            assertEquals("image/png", context.contentResolver.getType(uri))
            assertTrue(
                clipboard.primaryClip
                    ?.description
                    ?.extras
                    ?.getBoolean("android.content.extra.IS_REMOTE_DEVICE") == true,
            )
            assertTrue("remote image must not echo as a local change", observed.isEmpty())

            coordinator.copyImageToClipboard(image, "image/png")
            ShadowLooper.idleMainLooper()

            val localClip = checkNotNull(clipboard.primaryClip)
            val localUri = checkNotNull(localClip.getItemAt(0).uri)
            val localBytes = context.contentResolver.openInputStream(localUri)?.use { it.readBytes() }
            assertArrayEquals(image, localBytes)
            assertEquals("image/png", context.contentResolver.getType(localUri))
            assertEquals("Skein Link", localClip.description.label.toString())
            assertTrue(
                "history image re-copy must not carry the remote suppression marker",
                localClip.description.extras?.getBoolean("android.content.extra.IS_REMOTE_DEVICE") != true,
            )
        }

    @Test
    fun `remote write without subscribers does not suppress the next real local copy`() =
        runBlocking {
            val coordinator = newCoordinator()

            coordinator.applyRemoteText("remote while app UI is absent")
            ShadowLooper.idleMainLooper()

            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }
            coordinator.copyToClipboard("first local copy after reopening")
            ShadowLooper.idleMainLooper()

            assertEquals(listOf("first local copy after reopening"), observed)
        }

    @Test
    fun `copyToClipboard surfaces as a real local change`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }

            coordinator.copyToClipboard("history re-copy")
            ShadowLooper.idleMainLooper()

            assertEquals(listOf("history re-copy"), observed)
        }

    @Test
    fun `re-copying identical text is not suppressed by a stale text comparison`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }

            coordinator.copyToClipboard("same text")
            ShadowLooper.idleMainLooper()
            coordinator.copyToClipboard("same text")
            ShadowLooper.idleMainLooper()

            assertEquals(listOf("same text", "same text"), observed)
        }

    @Test
    fun `two independent subscribers both see the same local change`() =
        runBlocking {
            val coordinator = newCoordinator()
            val homeObserved = mutableListOf<String>()
            val accessibilityObserved = mutableListOf<String>()

            coordinator.observeLocalChanges { homeObserved.add(it.text) }
            coordinator.observeLocalChanges { accessibilityObserved.add(it.text) }

            coordinator.copyToClipboard("seen by both")
            ShadowLooper.idleMainLooper()

            assertEquals(listOf("seen by both"), homeObserved)
            assertEquals(listOf("seen by both"), accessibilityObserved)
        }

    @Test
    fun `Accessibility then Home, disposing Home leaves Accessibility receiving events`() =
        runBlocking {
            val coordinator = newCoordinator()
            val accessibilityObserved = mutableListOf<String>()
            val homeObserved = mutableListOf<String>()

            val unregisterAccessibility = coordinator.observeLocalChanges { accessibilityObserved.add(it.text) }
            val unregisterHome = coordinator.observeLocalChanges { homeObserved.add(it.text) }

            unregisterHome()
            coordinator.copyToClipboard("after Home disposed")
            ShadowLooper.idleMainLooper()

            assertEquals(
                "Accessibility's registration must be unaffected by Home unregistering",
                listOf("after Home disposed"),
                accessibilityObserved,
            )
            assertTrue("Home must not receive events after disposing", homeObserved.isEmpty())
            unregisterAccessibility()
        }

    @Test
    fun `Home then Accessibility, destroying Accessibility leaves Home receiving events`() =
        runBlocking {
            val coordinator = newCoordinator()
            val homeObserved = mutableListOf<String>()
            val accessibilityObserved = mutableListOf<String>()

            val unregisterHome = coordinator.observeLocalChanges { homeObserved.add(it.text) }
            val unregisterAccessibility = coordinator.observeLocalChanges { accessibilityObserved.add(it.text) }

            unregisterAccessibility()
            coordinator.copyToClipboard("after Accessibility destroyed")
            ShadowLooper.idleMainLooper()

            assertEquals(
                "Home's registration must be unaffected by Accessibility unregistering",
                listOf("after Accessibility destroyed"),
                homeObserved,
            )
            assertTrue(
                "Accessibility must not receive events after being destroyed",
                accessibilityObserved.isEmpty(),
            )
            unregisterHome()
        }

    @Test
    fun `remote apply with two subscribers registered does not echo to either`() =
        runBlocking {
            val coordinator = newCoordinator()
            val homeObserved = mutableListOf<String>()
            val accessibilityObserved = mutableListOf<String>()
            coordinator.observeLocalChanges { homeObserved.add(it.text) }
            coordinator.observeLocalChanges { accessibilityObserved.add(it.text) }

            coordinator.applyRemoteText("from Mac, two subscribers active")
            ShadowLooper.idleMainLooper()

            assertTrue("Home must not see the remote write as an outbound-worthy local change", homeObserved.isEmpty())
            assertTrue(
                "Accessibility must not see the remote write as an outbound-worthy local change",
                accessibilityObserved.isEmpty(),
            )
        }

    @Test
    fun `ingestExternallyReadText surfaces as a real local change`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }

            coordinator.ingestExternallyReadText("read via ClipboardReaderActivity")

            assertEquals(listOf("read via ClipboardReaderActivity"), observed)
        }

    @Test
    fun `telegram handle clip is preserved by the focusable reader path`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }

            coordinator.ingestExternallyReadClip(ClipData.newPlainText("Telegram", "@Quaaars"))

            assertEquals(listOf("@Quaaars"), observed)
        }

    @Test
    fun `externally read remote-tagged clip is not surfaced as local`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }

            coordinator.applyRemoteText("from Mac")
            ShadowLooper.idleMainLooper()
            val clipboard = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            coordinator.ingestExternallyReadText(
                text = "from Mac",
                clipLabel =
                    clipboard.primaryClip
                        ?.description
                        ?.label
                        ?.toString(),
            )

            assertTrue("the focusable reader must not turn a remote write into LOCAL", observed.isEmpty())
        }

    @Test
    fun `ingestExternallyReadText ignores blank text`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<String>()
            coordinator.observeLocalChanges { observed.add(it.text) }

            coordinator.ingestExternallyReadText("   ")

            assertTrue(observed.isEmpty())
        }

    @Test
    fun `ingestExternallyReadText shares changeId sequencing with the OS listener`() =
        runBlocking {
            val coordinator = newCoordinator()
            val observed = mutableListOf<Long>()
            coordinator.observeLocalChanges { observed.add(it.changeId) }

            coordinator.ingestExternallyReadText("external")
            coordinator.copyToClipboard("local")
            ShadowLooper.idleMainLooper()

            assertEquals(2, observed.size)
            assertTrue("changeId must increase monotonically across both paths", observed[0] < observed[1])
        }

    private fun newCoordinator(): ClipboardCoordinator {
        ClipboardCoordinator.resetForTesting()
        return ClipboardCoordinator.getInstance(context)
    }
}
