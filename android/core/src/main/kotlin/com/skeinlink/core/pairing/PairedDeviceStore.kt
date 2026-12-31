package com.skeinlink.core.pairing

interface PairedDeviceStore {
    suspend fun save(device: DeviceInfo)

    suspend fun load(): DeviceInfo?

    suspend fun clear()
}
