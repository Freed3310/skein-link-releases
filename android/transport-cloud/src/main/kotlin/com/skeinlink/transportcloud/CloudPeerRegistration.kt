package com.skeinlink.transportcloud

import com.skeinlink.core.crypto.CloudRelayCredential
import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.Socket

internal object CloudPeerRegistration {
    fun register(
        socket: Socket,
        input: DataInputStream,
        output: DataOutputStream,
        credentialForEpoch: (Long) -> CloudRelayCredential,
    ) {
        CloudRelayProtocol.register(input, output, onRegistered = { socket.soTimeout = 60_000 }, credentialForEpoch)
        socket.soTimeout = 10_000
    }
}
