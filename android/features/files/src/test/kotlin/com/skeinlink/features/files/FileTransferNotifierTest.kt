package com.skeinlink.features.files

import android.app.Notification
import android.app.NotificationManager
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.drawable.Icon
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class FileTransferNotifierTest {
    @Test
    fun `active send and receive have directional progress`() {
        val context = RuntimeEnvironment.getApplication()
        val notifier = FileTransferNotifier(context)
        val manager = context.getSystemService(NotificationManager::class.java)

        for (direction in FileTransferDirection.entries) {
            val item = item(direction = direction)
            notifier.progress(item)

            val notification = requireNotNull(shadowOf(manager).getNotification(item.id.hashCode()))
            val titleResource =
                if (direction == FileTransferDirection.SENT) {
                    R.string.files_notification_sending
                } else {
                    R.string.files_notification_receiving
                }
            assertEquals(
                context.getString(titleResource),
                notification.extras.getString(NotificationCompat.EXTRA_TITLE),
            )
            assertEquals(37, notification.extras.getInt(NotificationCompat.EXTRA_PROGRESS))
            val trackerIcon =
                notification.extras.getParcelable(NotificationCompat.EXTRA_PROGRESS_TRACKER_ICON, Icon::class.java)
            val trackerResource =
                if (direction == FileTransferDirection.SENT) {
                    R.drawable.ic_file_upload_tracker
                } else {
                    R.drawable.ic_file_download
                }
            assertEquals(trackerResource, trackerIcon?.resId)
            assertFalse(notification.extras.getBoolean(NotificationCompat.EXTRA_REQUEST_PROMOTED_ONGOING))
            assertTrue(notification.flags and Notification.FLAG_ONGOING_EVENT != 0)
        }
    }

    @Test
    fun `older Android keeps regular progress without promotion`() {
        val context = RuntimeEnvironment.getApplication()
        val item = item()
        FileTransferNotifier(context).progress(item)

        val manager = context.getSystemService(NotificationManager::class.java)
        val notification = requireNotNull(shadowOf(manager).getNotification(item.id.hashCode()))
        assertEquals(37, notification.extras.getInt(NotificationCompat.EXTRA_PROGRESS))
        assertEquals(100, notification.extras.getInt(NotificationCompat.EXTRA_PROGRESS_MAX))
        assertFalse(notification.extras.getBoolean(NotificationCompat.EXTRA_REQUEST_PROMOTED_ONGOING))
    }

    @Test
    fun `waiting transfer does not request promotion`() {
        val context = RuntimeEnvironment.getApplication()
        val item = item().copy(state = FileTransferState.WAITING)
        FileTransferNotifier(context).progress(item)

        val manager = context.getSystemService(NotificationManager::class.java)
        val notification = requireNotNull(shadowOf(manager).getNotification(item.id.hashCode()))
        assertFalse(notification.extras.getBoolean(NotificationCompat.EXTRA_REQUEST_PROMOTED_ONGOING))
    }

    @Test
    fun `completed transfer replaces ongoing progress notification`() {
        val context = RuntimeEnvironment.getApplication()
        val item = item()
        val notifier = FileTransferNotifier(context)
        notifier.progress(item)
        notifier.completed(item.copy(progress = 1f, state = FileTransferState.COMPLETED))

        val manager = context.getSystemService(NotificationManager::class.java)
        val notification = requireNotNull(shadowOf(manager).getNotification(item.id.hashCode()))
        assertFalse(notification.extras.getBoolean(NotificationCompat.EXTRA_REQUEST_PROMOTED_ONGOING))
        assertFalse(notification.flags and Notification.FLAG_ONGOING_EVENT != 0)
        assertTrue(notification.flags and Notification.FLAG_AUTO_CANCEL != 0)
    }

    @Test
    fun `promotion is limited to active transfer on Android 16 and newer`() {
        assertFalse(shouldPromoteFileTransfer(FileTransferState.IN_PROGRESS, 35))
        assertTrue(shouldPromoteFileTransfer(FileTransferState.IN_PROGRESS, 36))
        assertFalse(shouldPromoteFileTransfer(FileTransferState.WAITING, 36))
        assertFalse(shouldPromoteFileTransfer(FileTransferState.PAUSED, 36))
        assertFalse(shouldPromoteFileTransfer(FileTransferState.COMPLETED, 36))
    }

    @Test
    @GraphicsMode(GraphicsMode.Mode.NATIVE)
    fun `send tracker is a filled circle with contrasting arrow`() {
        val context = RuntimeEnvironment.getApplication()
        val drawable = requireNotNull(ContextCompat.getDrawable(context, R.drawable.ic_file_upload_tracker))
        val bitmap = Bitmap.createBitmap(24, 24, Bitmap.Config.ARGB_8888)
        drawable.setBounds(0, 0, 24, 24)
        drawable.draw(Canvas(bitmap))

        assertEquals(0, Color.alpha(bitmap.getPixel(0, 0)))
        assertTrue(
            "top=${Integer.toHexString(bitmap.getPixel(12, 3))}",
            Color.red(bitmap.getPixel(12, 3)) > 240,
        )
        assertTrue(Color.red(bitmap.getPixel(12, 12)) < 100)
        assertTrue(Color.red(bitmap.getPixel(16, 12)) < 100)
        assertTrue(Color.red(bitmap.getPixel(10, 9)) > 240)
    }

    private fun item(direction: FileTransferDirection = FileTransferDirection.SENT) =
        FileTransferItem(
            id = "test-${direction.name}",
            fileName = "document.pdf",
            mimeType = "application/pdf",
            sizeBytes = 100,
            direction = direction,
            peerName = "Mac",
            progress = 0.37f,
            state = FileTransferState.IN_PROGRESS,
            timestamp = 1,
        )
}
