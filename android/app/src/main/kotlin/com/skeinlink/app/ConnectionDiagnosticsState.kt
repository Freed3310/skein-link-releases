package com.skeinlink.app

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothManager
import android.content.Context
import android.content.pm.PackageManager
import android.net.ConnectivityManager
import android.os.Build
import androidx.core.content.ContextCompat

internal enum class BluetoothAvailability { AVAILABLE, OFF, PERMISSION_REQUIRED, UNSUPPORTED }

internal enum class ConnectionDiagnosticIssue(
    val title: Int,
    val detail: Int,
    val solution: Int,
) {
    SESSION_STOPPED(
        R.string.connection_info_session_title,
        R.string.connection_info_session_detail,
        R.string.connection_info_session_solution,
    ),
    BLUETOOTH_PERMISSION(
        R.string.connection_info_bluetooth_permission_title,
        R.string.connection_info_bluetooth_permission_detail,
        R.string.connection_info_bluetooth_permission_solution,
    ),
    BLUETOOTH_OFF(
        R.string.connection_info_bluetooth_off_title,
        R.string.connection_info_bluetooth_off_detail,
        R.string.connection_info_bluetooth_off_solution,
    ),
    BLUETOOTH_UNSUPPORTED(
        R.string.connection_info_bluetooth_unavailable_title,
        R.string.connection_info_bluetooth_unavailable_detail,
        R.string.connection_info_bluetooth_unavailable_solution,
    ),
    WIFI_PERMISSION(
        R.string.connection_info_wifi_permission_title,
        R.string.connection_info_wifi_permission_detail,
        R.string.connection_info_wifi_permission_solution,
    ),
    NO_NETWORK(
        R.string.connection_info_network_title,
        R.string.connection_info_network_detail,
        R.string.connection_info_network_solution,
    ),
    CLOUD_DISABLED(
        R.string.connection_info_cloud_title,
        R.string.connection_info_cloud_detail,
        R.string.connection_info_cloud_solution,
    ),
}

internal data class ConnectionDiagnosticsState(
    val sessionRunning: Boolean,
    val bluetooth: BluetoothAvailability,
    val nearbyWifiGranted: Boolean,
    val networkAvailable: Boolean,
    val cloudEnabled: Boolean,
) {
    val issues: List<ConnectionDiagnosticIssue>
        get() =
            buildList {
                if (!sessionRunning) add(ConnectionDiagnosticIssue.SESSION_STOPPED)
                when (bluetooth) {
                    BluetoothAvailability.AVAILABLE -> Unit
                    BluetoothAvailability.OFF -> add(ConnectionDiagnosticIssue.BLUETOOTH_OFF)
                    BluetoothAvailability.PERMISSION_REQUIRED -> add(ConnectionDiagnosticIssue.BLUETOOTH_PERMISSION)
                    BluetoothAvailability.UNSUPPORTED -> add(ConnectionDiagnosticIssue.BLUETOOTH_UNSUPPORTED)
                }
                if (!nearbyWifiGranted) add(ConnectionDiagnosticIssue.WIFI_PERMISSION)
                if (!networkAvailable) add(ConnectionDiagnosticIssue.NO_NETWORK)
                if (!cloudEnabled) add(ConnectionDiagnosticIssue.CLOUD_DISABLED)
            }
}

@SuppressLint("MissingPermission", "InlinedApi")
internal fun readConnectionDiagnostics(context: Context): ConnectionDiagnosticsState {
    fun granted(permission: String) =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    val bluetooth =
        when {
            !context.packageManager.hasSystemFeature(
                PackageManager.FEATURE_BLUETOOTH_LE,
            ) -> BluetoothAvailability.UNSUPPORTED
            !granted(
                Manifest.permission.BLUETOOTH_CONNECT,
            ) ||
                !granted(Manifest.permission.BLUETOOTH_ADVERTISE) -> BluetoothAvailability.PERMISSION_REQUIRED
            else -> {
                try {
                    if (context.getSystemService(BluetoothManager::class.java)?.adapter?.isEnabled == true) {
                        BluetoothAvailability.AVAILABLE
                    } else {
                        BluetoothAvailability.OFF
                    }
                } catch (_: SecurityException) {
                    BluetoothAvailability.PERMISSION_REQUIRED
                }
            }
        }
    val network = context.getSystemService(ConnectivityManager::class.java)
    return ConnectionDiagnosticsState(
        sessionRunning = ConnectionService.isSessionRunning,
        bluetooth = bluetooth,
        nearbyWifiGranted =
            Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU || granted(Manifest.permission.NEARBY_WIFI_DEVICES),
        networkAvailable = network.activeNetwork != null,
        cloudEnabled = TransportPriorityStore.cloudFallbackEnabled.value,
    )
}
