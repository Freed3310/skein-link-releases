package com.skeinlink.app

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.provider.Settings
import androidx.core.content.ContextCompat
import androidx.core.net.toUri
import com.skeinlink.features.control.openAccessibilitySettings
import com.skeinlink.features.notifications.openNotificationAccessSettings

@SuppressLint("InlinedApi")
internal fun systemPermissionItems(
    state: PermissionSectionState,
    context: Context,
    launchNearby: () -> Unit,
    launchMedia: () -> Unit,
    launchCalendar: () -> Unit,
    launchMicrophone: () -> Unit,
): List<PermissionItem> =
    buildList {
        add(
            PermissionItem(R.string.settings_permission_notifications, state.notificationAccess) {
                openNotificationAccessSettings(context)
            },
        )
        add(
            PermissionItem(R.string.settings_permission_nearby, state.nearbyDevices) {
                if (state.nearbyDevices) openApplicationSettings(context) else launchNearby()
            },
        )
        add(
            PermissionItem(R.string.settings_permission_accessibility, state.accessibility) {
                openAccessibilitySettings(context)
            },
        )
        add(
            PermissionItem(R.string.settings_permission_all_files, state.allFilesAccess) {
                openAllFilesAccessSettings(context)
            },
        )
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            add(
                PermissionItem(R.string.settings_permission_media, state.mediaAccess) {
                    if (state.mediaAccess) openApplicationSettings(context) else launchMedia()
                },
            )
        }
        add(
            PermissionItem(R.string.settings_permission_calendar, state.calendarAccess) {
                if (state.calendarAccess) openApplicationSettings(context) else launchCalendar()
            },
        )
        add(
            PermissionItem(R.string.settings_permission_microphone, state.microphoneAccess) {
                if (state.microphoneAccess) openApplicationSettings(context) else launchMicrophone()
            },
        )
        add(
            PermissionItem(R.string.settings_permission_dnd_alarm, state.notificationPolicyAccess) {
                openNotificationPolicySettings(context)
            },
        )
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            add(
                PermissionItem(R.string.settings_permission_full_screen_alarm, state.fullScreenIntentAccess) {
                    openFullScreenIntentSettings(context)
                },
            )
        }
    }

internal fun hasNearbyDevicesPermission(context: Context): Boolean =
    nearbyDevicesPermissions().all {
        ContextCompat.checkSelfPermission(context, it) == PackageManager.PERMISSION_GRANTED
    }

internal fun hasPermission(
    context: Context,
    permission: String,
): Boolean = ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

internal fun mediaPermissions(): Array<String> =
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
        arrayOf(
            Manifest.permission.READ_MEDIA_IMAGES,
            Manifest.permission.READ_MEDIA_VIDEO,
            Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED,
        )
    } else if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
        arrayOf(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO)
    } else {
        emptyArray()
    }

internal fun hasMediaPermission(context: Context): Boolean =
    mediaPermissions().all { ContextCompat.checkSelfPermission(context, it) == PackageManager.PERMISSION_GRANTED }

internal fun nearbyDevicesPermissions(): Array<String> =
    buildList {
        add(Manifest.permission.BLUETOOTH_CONNECT)
        add(Manifest.permission.BLUETOOTH_ADVERTISE)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            add(Manifest.permission.NEARBY_WIFI_DEVICES)
        }
    }.toTypedArray()

internal fun openApplicationSettings(context: Context) {
    context.startActivity(
        Intent(
            Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
            "package:${context.packageName}".toUri(),
        ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
    )
}

internal fun openAllFilesAccessSettings(context: Context) {
    val appSettings =
        Intent(
            Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION,
            "package:${context.packageName}".toUri(),
        ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    runCatching { context.startActivity(appSettings) }
        .onFailure {
            context.startActivity(
                Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
            )
        }
}

internal fun openNotificationPolicySettings(context: Context) {
    context.startActivity(
        Intent(Settings.ACTION_NOTIFICATION_POLICY_ACCESS_SETTINGS)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
    )
}

internal fun openFullScreenIntentSettings(context: Context) {
    if (Build.VERSION.SDK_INT < Build.VERSION_CODES.UPSIDE_DOWN_CAKE) return
    val intent =
        Intent(
            Settings.ACTION_MANAGE_APP_USE_FULL_SCREEN_INTENT,
            "package:${context.packageName}".toUri(),
        ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    runCatching { context.startActivity(intent) }
        .onFailure { openApplicationSettings(context) }
}
