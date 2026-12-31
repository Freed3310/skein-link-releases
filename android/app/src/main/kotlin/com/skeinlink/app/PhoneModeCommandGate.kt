package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import java.util.LinkedHashSet

internal class PhoneModeCommandGate {
    private val seenRequestIds = LinkedHashSet<String>()

    @Synchronized
    fun accept(
        command: Message.PhoneModeCommand,
        now: Long,
    ): Boolean {
        val ageMs = now - command.createdAt
        if (command.requestId.isBlank() || command.requestId.length > 100 || ageMs !in -5_000..30_000) {
            return false
        }
        val isNew = seenRequestIds.add(command.requestId)
        if (isNew && seenRequestIds.size > 128) seenRequestIds.remove(seenRequestIds.first())
        return isNew
    }
}
