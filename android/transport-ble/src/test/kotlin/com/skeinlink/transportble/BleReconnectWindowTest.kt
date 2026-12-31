package com.skeinlink.transportble

import org.junit.Assert.assertEquals
import org.junit.Test

class BleReconnectWindowTest {
    @Test
    fun onlyAuthenticatedDisconnectStartsABoundedWindow() {
        val window = BleReconnectWindow()
        assertEquals(0, window.remainingMs(100))
        window.onAuthenticatedDisconnect(200)
        assertEquals(12_000, window.remainingMs(200))
        assertEquals(3_000, window.remainingMs(9_200))
        assertEquals(0, window.remainingMs(12_200))
        assertEquals(0, window.remainingMs(12_500))
    }

    @Test
    fun stoppingDropsTheOldDeadline() {
        val window = BleReconnectWindow()
        window.onAuthenticatedDisconnect(100)
        window.clear()
        assertEquals(0, window.remainingMs(101))
        window.onAuthenticatedDisconnect(300)
        assertEquals(12_000, window.remainingMs(300))
    }
}
