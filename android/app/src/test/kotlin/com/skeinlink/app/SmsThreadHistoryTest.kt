package com.skeinlink.app

import android.Manifest
import android.content.ContentProvider
import android.content.ContentValues
import android.database.MatrixCursor
import android.net.Uri
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowContentResolver

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = android.app.Application::class)
class SmsThreadHistoryTest {
    @Test
    fun includesOlderConversationsAfterThousandRecentMessages() {
        val app = RuntimeEnvironment.getApplication()
        shadowOf(app).grantPermissions(Manifest.permission.READ_SMS)
        ShadowContentResolver.registerProviderInternal("sms", HistoryProvider())
        ShadowContentResolver.registerProviderInternal("mms", HistoryProvider())
        val threads = SmsDataSource(app, ContactDataSource(app)).threads()
        assertEquals(listOf("1", "2", "3"), threads.map { it.threadId })
        assertEquals(1000, threads.first().unreadCount)
        assertEquals("latest", threads.first().preview)
    }

    private class HistoryProvider : ContentProvider() {
        override fun onCreate() = true

        override fun query(
            uri: Uri,
            projection: Array<out String>?,
            selection: String?,
            selectionArgs: Array<out String>?,
            sortOrder: String?,
        ) = MatrixCursor(requireNotNull(projection)).apply {
            val limited = sortOrder?.contains("LIMIT 1000") == true
            when {
                uri.authority == "sms" -> {
                    repeat(1000) { addRow(arrayOf<Any?>("1", "123", if (it == 0) "latest" else "old", 5000 - it, 0)) }
                    if (!limited) addRow(arrayOf<Any?>("2", "234", "earlier", 3000, 1))
                }
                uri.pathSegments.isEmpty() -> {
                    repeat(1000) { addRow(arrayOf<Any?>(it, "1", 2, 1)) }
                    if (!limited) addRow(arrayOf<Any?>(1001, "3", 1, 1))
                }
            }
        }

        override fun insert(
            uri: Uri,
            values: ContentValues?,
        ): Uri? = error("unexpected write")

        override fun delete(
            uri: Uri,
            selection: String?,
            selectionArgs: Array<out String>?,
        ): Int = error("unexpected write")

        override fun update(
            uri: Uri,
            values: ContentValues?,
            selection: String?,
            selectionArgs: Array<out String>?,
        ): Int = error("unexpected write")

        override fun getType(uri: Uri): String? = null
    }
}
