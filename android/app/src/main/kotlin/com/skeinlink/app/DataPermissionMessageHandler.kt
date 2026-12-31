package com.skeinlink.app

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Environment
import androidx.core.content.ContextCompat
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.TransportRouter
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

internal class DataPermissionMessageHandler(
    context: Context,
) {
    private val context = context.applicationContext

    suspend fun handle(
        message: Message?,
        router: TransportRouter,
        sendMutex: Mutex,
    ): Boolean =
        when (message) {
            is Message.DataPermissionStatusRequest -> {
                val response =
                    Message.DataPermissionStatus(
                        requestId = message.requestId,
                        files = hasFileAccess(),
                        photos = hasPhotoAccess(),
                        contacts = granted(Manifest.permission.READ_CONTACTS),
                    )
                sendMutex.withLock {
                    router.send(MessageCodec.encode(response), DeliveryPolicy.LIVE_EVENT)
                }
                true
            }
            Message.OpenAppSettings -> {
                openAppSettings()
                true
            }
            else -> false
        }

    private fun hasFileAccess(): Boolean =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            Environment.isExternalStorageManager()
        } else {
            granted(Manifest.permission.READ_EXTERNAL_STORAGE)
        }

    private fun hasPhotoAccess(): Boolean =
        when {
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE ->
                granted(Manifest.permission.READ_MEDIA_IMAGES) ||
                    granted(Manifest.permission.READ_MEDIA_VIDEO) ||
                    granted(Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU ->
                granted(Manifest.permission.READ_MEDIA_IMAGES) || granted(Manifest.permission.READ_MEDIA_VIDEO)
            else -> granted(Manifest.permission.READ_EXTERNAL_STORAGE)
        }

    private fun granted(permission: String): Boolean =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    private fun openAppSettings() {
        val flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP
        val intent =
            Intent(context, MainActivity::class.java)
                .setAction(MainActivity.ACTION_OPEN_PERMISSIONS)
                .addFlags(flags)
        context.postPermissionsRequest(intent)
        context.startActivity(intent)
    }
}
