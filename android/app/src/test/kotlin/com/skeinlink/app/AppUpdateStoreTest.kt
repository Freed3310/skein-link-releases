package com.skeinlink.app

import android.app.Application
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
@OptIn(ExperimentalCoroutinesApi::class)
class AppUpdateStoreTest {
    @Test
    fun `expired limit allows recheck and preserves the last release`() =
        runTest {
            val release = AppUpdateResult.Available("v0.3.0")
            val limit = AppUpdateResult.RateLimited(1)
            val responses = listOf(release, limit, AppUpdateResult.UpToDate).iterator()
            val store = AppUpdateStore(this) { responses.next() }
            store.checkOnLaunch()
            runCurrent()
            store.dismissNotice()
            store.checkManually()
            runCurrent()
            assertEquals(release, store.state.value.available)
            assertEquals(limit, store.state.value.notice)
            store.dismissNotice()
            store.checkManually()
            runCurrent()
            assertEquals(AppUpdateResult.UpToDate, store.state.value.notice)
            assertNull(store.state.value.available)
        }

    @Test
    fun `primary and secondary limits respect server headers`() {
        val now = System.currentTimeMillis() / 1000
        val reset = (now + 180).toString()
        val primary = appUpdateResult(403, "", "0.2.0", remaining = "0", reset = reset)
        assertEquals(AppUpdateResult.RateLimited(now + 180), primary)
        val secondary = appUpdateResult(403, "", "0.2.0", retryAfter = "120")
        assertTrue(secondary is AppUpdateResult.RateLimited && secondary.retryAt >= now + 120)
        assertTrue(appUpdateResult(403, "secondary rate limit", "0.2.0") is AppUpdateResult.RateLimited)
    }

    @Test
    fun `background limit stays quiet and manual check reuses it`() =
        runTest {
            var requests = 0
            val store =
                AppUpdateStore(this) {
                    requests++
                    appUpdateResult(429, "", "0.2.0")
                }
            store.checkOnLaunch()
            runCurrent()
            assertNull(store.state.value.notice)
            store.checkManually()
            runCurrent()
            assertTrue(store.state.value.notice is AppUpdateResult.RateLimited)
            assertFalse(store.state.value.checkingManually)
            assertEquals(1, requests)
        }

    @Test
    fun `compares version parts as numbers and ignores build metadata`() {
        val result = appUpdateResult(200, """{"tag_name":"v0.10.0"}""", "0.9.9")
        assertEquals(AppUpdateResult.Available("v0.10.0"), result)
        assertEquals(AppUpdateResult.UpToDate, appUpdateResult(200, """{"tag_name":"v1.0.0+build.3"}""", "1.0.0"))
        assertEquals(AppUpdateResult.UpToDate, appUpdateResult(200, """{"tag_name":"v1.0.0"}""", "1.0.1"))
    }

    @Test
    fun `unpublished releases and network errors have distinct results`() {
        assertEquals(AppUpdateResult.NoPublishedRelease, appUpdateResult(404, "", "0.1.0"))
        assertEquals(
            AppUpdateResult.NoPublishedRelease,
            appUpdateResult(200, """{"tag_name":"v1.0.0", "prerelease":true}""", "0.1.0"),
        )
        assertTrue(appUpdateResult(429, "", "0.1.0") is AppUpdateResult.RateLimited)
        assertEquals(AppUpdateResult.Unavailable, appUpdateResult(403, "Forbidden", "0.2.0"))
        assertEquals(AppUpdateResult.Unavailable, appUpdateResult(200, "{", "0.1.0"))
    }

    @Test
    fun `manual check joins the one startup request and shows its result`() =
        runTest {
            val response = CompletableDeferred<AppUpdateResult>()
            var requests = 0
            val store =
                AppUpdateStore(this) {
                    requests++
                    response.await()
                }

            store.checkOnLaunch()
            store.checkOnLaunch()
            store.checkManually()
            response.complete(AppUpdateResult.UpToDate)
            runCurrent()

            assertEquals(1, requests)
            assertEquals(AppUpdateResult.UpToDate, store.state.value.notice)
            assertFalse(store.state.value.checkingManually)
        }

    @Test
    fun `background update opens a notice and later leaves the banner in place`() =
        runTest {
            val release = AppUpdateResult.Available("v0.1.1")
            val store = AppUpdateStore(this) { release }
            store.checkOnLaunch()
            runCurrent()
            assertEquals(release, store.state.value.notice)

            store.dismissNotice()
            assertNull(store.state.value.notice)
            assertEquals(release, store.state.value.available)
            assertEquals("$APP_RELEASES_PAGE/tag/v0.1.1", release.url)
        }

    @Test
    fun `unavailable startup checks stay quiet but manual checks show an error`() =
        runTest {
            val store = AppUpdateStore(this) { AppUpdateResult.Unavailable }
            store.checkOnLaunch()
            runCurrent()
            assertNull(store.state.value.notice)

            store.checkManually()
            runCurrent()
            assertNotNull(store.state.value.notice)
            assertEquals(AppUpdateResult.Unavailable, store.state.value.notice)
        }
}
