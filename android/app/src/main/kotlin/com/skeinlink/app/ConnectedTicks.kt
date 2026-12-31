package com.skeinlink.app

import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.emptyFlow
import kotlinx.coroutines.flow.flatMapLatest
import kotlinx.coroutines.flow.flow

@OptIn(ExperimentalCoroutinesApi::class)
internal fun connectedTicks(
    eligible: Flow<Boolean>,
    intervalMillis: Long,
): Flow<Unit> =
    eligible.distinctUntilChanged().flatMapLatest { connected ->
        if (connected) {
            flow {
                while (true) {
                    delay(intervalMillis)
                    emit(Unit)
                }
            }
        } else {
            emptyFlow()
        }
    }
