package com.skeinlink.app

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ConnectionDiagnosticsStateTest {
    private val available =
        ConnectionDiagnosticsState(
            sessionRunning = true,
            bluetooth = BluetoothAvailability.AVAILABLE,
            nearbyWifiGranted = true,
            networkAvailable = true,
            cloudEnabled = true,
        )

    @Test
    fun `working local channels report no confirmed obstacles`() {
        assertTrue(available.issues.isEmpty())
    }

    @Test
    fun `permission denial is not reported as Bluetooth being off`() {
        val issues = available.copy(bluetooth = BluetoothAvailability.PERMISSION_REQUIRED).issues
        assertEquals(listOf(ConnectionDiagnosticIssue.BLUETOOTH_PERMISSION), issues)
        assertFalse(issues.contains(ConnectionDiagnosticIssue.BLUETOOTH_OFF))
    }

    @Test
    fun `independent channel limitations are reported together`() {
        val issues =
            available
                .copy(
                    bluetooth = BluetoothAvailability.OFF,
                    networkAvailable = false,
                    cloudEnabled = false,
                ).issues
        assertEquals(
            listOf(
                ConnectionDiagnosticIssue.BLUETOOTH_OFF,
                ConnectionDiagnosticIssue.NO_NETWORK,
                ConnectionDiagnosticIssue.CLOUD_DISABLED,
            ),
            issues,
        )
    }

    @Test
    fun `a stopped session and missing discovery permission are visible`() {
        val issues = available.copy(sessionRunning = false, nearbyWifiGranted = false).issues
        assertTrue(issues.contains(ConnectionDiagnosticIssue.SESSION_STOPPED))
        assertTrue(issues.contains(ConnectionDiagnosticIssue.WIFI_PERMISSION))
    }
}
