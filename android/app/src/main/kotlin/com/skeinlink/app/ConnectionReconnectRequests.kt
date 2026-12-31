package com.skeinlink.app

import com.skeinlink.core.transport.ReconnectSignal

internal object ConnectionReconnectRequests {
    val signal = ReconnectSignal()

    fun request() = signal.request()
}
