package com.skeinlink.app

import android.Manifest
import android.app.NotificationManager
import android.content.Context
import android.os.Build
import android.os.Environment
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import com.skeinlink.features.control.isAccessibilityServiceEnabled
import com.skeinlink.features.notifications.isNotificationAccessGranted

@Stable
internal class PermissionSectionState(
    context: Context,
) {
    var notificationAccess by mutableStateOf(isNotificationAccessGranted(context))
    var nearbyDevices by mutableStateOf(hasNearbyDevicesPermission(context))
    var accessibility by mutableStateOf(isAccessibilityServiceEnabled(context))
    var allFilesAccess by mutableStateOf(Environment.isExternalStorageManager())
    var mediaAccess by mutableStateOf(hasMediaPermission(context))
    var calendarAccess by mutableStateOf(hasCalendarPermission(context))
    var microphoneAccess by mutableStateOf(hasPermission(context, Manifest.permission.RECORD_AUDIO))
    var notificationPolicyAccess by mutableStateOf(hasNotificationPolicyAccess(context))
    var fullScreenIntentAccess by mutableStateOf(hasFullScreenIntentAccess(context))
    val personal = createPersonalPermissionState(context)

    fun refresh(context: Context) {
        notificationAccess = isNotificationAccessGranted(context)
        nearbyDevices = hasNearbyDevicesPermission(context)
        accessibility = isAccessibilityServiceEnabled(context)
        allFilesAccess = Environment.isExternalStorageManager()
        mediaAccess = hasMediaPermission(context)
        calendarAccess = hasCalendarPermission(context)
        microphoneAccess = hasPermission(context, Manifest.permission.RECORD_AUDIO)
        notificationPolicyAccess = hasNotificationPolicyAccess(context)
        fullScreenIntentAccess = hasFullScreenIntentAccess(context)
        personal.contacts = hasPermission(context, Manifest.permission.READ_CONTACTS)
        personal.messages = hasPermission(context, Manifest.permission.READ_SMS)
        personal.calls = hasPermission(context, Manifest.permission.ANSWER_PHONE_CALLS)
    }
}

@Composable
internal fun rememberPermissionSectionState(context: Context): PermissionSectionState =
    remember { PermissionSectionState(context) }

private fun hasNotificationPolicyAccess(context: Context): Boolean =
    context.getSystemService(NotificationManager::class.java).isNotificationPolicyAccessGranted

private fun hasFullScreenIntentAccess(context: Context): Boolean =
    Build.VERSION.SDK_INT < Build.VERSION_CODES.UPSIDE_DOWN_CAKE ||
        context.getSystemService(NotificationManager::class.java).canUseFullScreenIntent()

private fun createPersonalPermissionState(context: Context): PersonalPermissionState =
    PersonalPermissionState(
        contacts = hasPermission(context, Manifest.permission.READ_CONTACTS),
        messages = hasPermission(context, Manifest.permission.READ_SMS),
        calls = hasPermission(context, Manifest.permission.ANSWER_PHONE_CALLS),
    )
