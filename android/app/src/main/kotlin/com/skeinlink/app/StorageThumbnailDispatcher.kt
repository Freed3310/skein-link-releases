package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

@Suppress("TooGenericExceptionCaught")
internal class StorageThumbnailDispatcher(
    scope: CoroutineScope,
    private val generate: (Message.StorageThumbnailRequest) -> Message.StorageThumbnailResult,
    capacity: Int = 64,
) {
    private class Work(
        val request: Message.StorageThumbnailRequest,
        val isCurrent: () -> Boolean,
        val respond: suspend (Message.StorageThumbnailResult) -> Unit,
    )

    private val queue = Channel<Work>(capacity)
    private val workers =
        List(2) {
            scope.launch(Dispatchers.IO) {
                for (work in queue) {
                    try {
                        if (!work.isCurrent()) continue
                        val response =
                            try {
                                generate(work.request)
                            } catch (error: CancellationException) {
                                throw error
                            } catch (_: Exception) {
                                Message.StorageThumbnailResult(
                                    work.request.requestId,
                                    work.request.entryId,
                                    error = "preview_unavailable",
                                )
                            }
                        if (work.isCurrent()) work.respond(response)
                    } catch (error: CancellationException) {
                        if (!isActive) throw error
                    } catch (error: Exception) {
                        android.util.Log.w("StorageThumbnails", "Thumbnail request failed", error)
                    }
                }
            }
        }

    fun submit(
        request: Message.StorageThumbnailRequest,
        isCurrent: () -> Boolean,
        respond: suspend (Message.StorageThumbnailResult) -> Unit,
    ): Boolean = queue.trySend(Work(request, isCurrent, respond)).isSuccess

    fun close() {
        queue.cancel()
        workers.forEach { it.cancel() }
    }
}
