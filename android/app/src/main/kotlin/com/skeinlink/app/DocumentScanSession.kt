package com.skeinlink.app

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.io.File

internal object DocumentScanSession {
    private val cleanupScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val current = MutableStateFlow<String?>(null)
    val requestId = current.asStateFlow()

    fun cleanup(
        pending: Job?,
        pdf: File?,
    ) {
        cleanupScope.launch {
            pending?.join()
            pdf?.delete()
        }
    }

    fun start(id: String) {
        current.value = id
    }

    fun end(id: String) {
        current.compareAndSet(id, null)
    }
}
