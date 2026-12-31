package com.skeinlink.features.files

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import java.net.HttpURLConnection
import java.net.SocketException
import java.util.concurrent.atomic.AtomicReference

internal class FileTransferControl {
    val resumeRevision = MutableStateFlow(0L)

    @Volatile var paused: Boolean = false
        private set

    @Volatile var cancelled: Boolean = false
        private set

    @Volatile private var routeClosed = false

    @Volatile var routeCurrent: () -> Boolean = { true }

    private val resumeSignal = AtomicReference(CompletableDeferred<Unit>().also { it.complete(Unit) })
    private val connection = AtomicReference<HttpURLConnection?>(null)

    fun attach(connection: HttpURLConnection) {
        this.connection.set(connection)
        if (cancelled || routeClosed || !routeCurrent()) {
            connection.disconnect()
            detach(connection)
            throw SocketException("File route changed")
        }
    }

    fun detach(connection: HttpURLConnection) {
        this.connection.compareAndSet(connection, null)
    }

    fun interruptConnection() {
        connection.get()?.disconnect()
    }

    fun closeRoute() {
        routeClosed = true
        interruptConnection()
    }

    fun pause() {
        if (cancelled) return
        paused = true
        resumeSignal.set(CompletableDeferred())
    }

    fun resume() {
        paused = false
        resumeSignal.getAndSet(CompletableDeferred<Unit>().also { it.complete(Unit) }).complete(Unit)
        resumeRevision.update { it + 1 }
    }

    fun cancel() {
        cancelled = true
        paused = false
        resumeSignal.getAndSet(CompletableDeferred<Unit>().also { it.complete(Unit) }).complete(Unit)
        connection.get()?.disconnect()
    }

    suspend fun awaitReady() {
        currentCoroutineContext().ensureActive()
        ensureRoute()
        while (paused && !cancelled) {
            resumeSignal.get().await()
        }
        ensureRoute()
    }

    private fun ensureRoute() {
        if (cancelled || routeClosed) throw CancellationException("Transfer interrupted")
        if (!routeCurrent()) throw SocketException("File route changed")
    }
}
