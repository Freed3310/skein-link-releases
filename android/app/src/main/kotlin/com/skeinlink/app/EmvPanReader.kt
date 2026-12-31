package com.skeinlink.app

internal object EmvPanReader {
    sealed interface Result {
        data class Number(
            val pan: String,
        ) : Result

        data object NotPaymentCard : Result

        data object NumberUnavailable : Result
    }

    private val ppse = "2PAY.SYS.DDF01".toByteArray(Charsets.US_ASCII)
    private const val MAX_RESPONSE_BYTES = 4_096
    private const val MAX_AIDS = 4
    private const val MAX_RECORDS_PER_APP = 8

    @Suppress("ReturnCount")
    fun read(exchange: (ByteArray) -> ByteArray): Result {
        val directory = responseData(exchange, select(ppse)) ?: return Result.NotPaymentCard
        val aids = EmvTlv.findValues(directory, 0x4F).filter { it.size in 5..16 }.take(MAX_AIDS)
        if (aids.isEmpty()) return Result.NumberUnavailable
        val pan = aids.firstNotNullOfOrNull { readApplication(exchange, it) }
        return pan?.let(Result::Number) ?: Result.NumberUnavailable
    }

    @Suppress("ReturnCount")
    private fun readApplication(
        exchange: (ByteArray) -> ByteArray,
        aid: ByteArray,
    ): String? {
        val application = responseData(exchange, select(aid)) ?: return null
        findPan(application)?.let { return it }
        val pdol = EmvTlv.findValues(application, 0x9F38).firstOrNull()
        val gpo = responseData(exchange, processingOptions(pdol)) ?: return null
        return findPan(gpo) ?: readRecords(exchange, gpo)
    }

    private fun readRecords(
        exchange: (ByteArray) -> ByteArray,
        gpo: ByteArray,
    ): String? {
        val taggedAfl = EmvTlv.findValues(gpo, 0x94).firstOrNull()
        val primitiveGpo = EmvTlv.findValues(gpo, 0x80).firstOrNull()
        val afl = taggedAfl ?: primitiveGpo?.drop(2)?.toByteArray() ?: return null
        return afl
            .asList()
            .chunked(4)
            .asSequence()
            .mapNotNull(::recordRange)
            .flatMap { (sfi, records) -> records.asSequence().map { record -> sfi to record } }
            .take(MAX_RECORDS_PER_APP)
            .firstNotNullOfOrNull { (sfi, record) ->
                val command = byteArrayOf(0, 0xB2.toByte(), record.toByte(), ((sfi shl 3) or 4).toByte(), 0)
                responseData(exchange, command)?.let(::findPan)
            }
    }

    private fun recordRange(entry: List<Byte>): Pair<Int, IntRange>? {
        if (entry.size != 4) return null
        val sfi = (entry[0].toInt() and 0xF8) ushr 3
        val first = entry[1].toInt() and 0xFF
        val last = entry[2].toInt() and 0xFF
        return if (sfi in 1..30 && first in 1..16 && last in first..16) sfi to (first..last) else null
    }

    private fun select(name: ByteArray): ByteArray =
        byteArrayOf(0, 0xA4.toByte(), 4, 0, name.size.toByte()) + name + byteArrayOf(0)

    private fun processingOptions(pdol: ByteArray?): ByteArray {
        val data = pdol?.let(::emptyDolValues) ?: byteArrayOf()
        val template = byteArrayOf(0x83.toByte(), data.size.toByte()) + data
        return byteArrayOf(0x80.toByte(), 0xA8.toByte(), 0, 0, template.size.toByte()) + template + byteArrayOf(0)
    }

    @Suppress("ReturnCount")
    private fun emptyDolValues(pdol: ByteArray): ByteArray {
        val values = ArrayList<Byte>()
        var offset = 0
        while (offset < pdol.size) {
            val tag = EmvTlv.readTag(pdol, offset) ?: return byteArrayOf()
            offset = tag.second
            if (offset >= pdol.size) return byteArrayOf()
            val length = pdol[offset++].toInt() and 0xFF
            if (values.size + length > 240) return byteArrayOf()
            repeat(length) { values.add(0) }
        }
        return values.toByteArray()
    }

    private fun responseData(
        exchange: (ByteArray) -> ByteArray,
        command: ByteArray,
    ): ByteArray? {
        val response = exchange(command)
        return response
            .takeIf {
                it.size in 3..MAX_RESPONSE_BYTES &&
                    it[it.lastIndex - 1] == 0x90.toByte() &&
                    it.last() == 0.toByte()
            }?.copyOfRange(0, response.size - 2)
    }

    private fun findPan(data: ByteArray): String? =
        EmvTlv.findValues(data, 0x5A).firstNotNullOfOrNull { decodePan(it, trackTwo = false) }
            ?: EmvTlv.findValues(data, 0x57).firstNotNullOfOrNull { decodePan(it, trackTwo = true) }

    private fun decodePan(
        data: ByteArray,
        trackTwo: Boolean,
    ): String? {
        val nibbles = data.flatMap { byte -> listOf((byte.toInt() ushr 4) and 0xF, byte.toInt() and 0xF) }
        val terminator = if (trackTwo) 0xD else 0xF
        if (trackTwo && terminator !in nibbles) return null
        val panDigits = nibbles.takeWhile { it != terminator }
        return panDigits
            .takeIf { digits -> digits.all { it in 0..9 } }
            ?.joinToString(separator = "")
            ?.takeIf(::validPan)
    }
}

private fun validPan(pan: String): Boolean {
    if (pan.length !in 12..19) return false
    var sum = 0
    for ((index, char) in pan.reversed().withIndex()) {
        var digit = char.digitToInt()
        if (index % 2 == 1) {
            digit *= 2
            if (digit > 9) digit -= 9
        }
        sum += digit
    }
    return sum % 10 == 0
}

private object EmvTlv {
    private const val MAX_RESPONSE_BYTES = 4_096

    fun findValues(
        data: ByteArray,
        wantedTag: Int,
    ): List<ByteArray> {
        val found = ArrayList<ByteArray>()
        collectValues(data, wantedTag, 0, found)
        return found
    }

    @Suppress("CyclomaticComplexMethod", "ReturnCount")
    private fun collectValues(
        data: ByteArray,
        wantedTag: Int,
        depth: Int,
        found: MutableList<ByteArray>,
    ) {
        if (depth > 5 || data.size > MAX_RESPONSE_BYTES) return
        var offset = 0
        while (offset < data.size) {
            val start = offset
            val tag = readTag(data, offset) ?: return
            offset = tag.second
            if (offset >= data.size) return
            val firstLength = data[offset++].toInt() and 0xFF
            val length =
                when {
                    firstLength < 0x80 -> firstLength
                    firstLength == 0x81 && offset < data.size -> data[offset++].toInt() and 0xFF
                    firstLength == 0x82 && offset + 1 < data.size ->
                        ((data[offset++].toInt() and 0xFF) shl 8) or (data[offset++].toInt() and 0xFF)
                    else -> return
                }
            if (length > data.size - offset) return
            val value = data.copyOfRange(offset, offset + length)
            if (tag.first == wantedTag) found.add(value)
            if ((data[start].toInt() and 0x20) != 0) collectValues(value, wantedTag, depth + 1, found)
            offset += length
        }
    }

    @Suppress("ReturnCount")
    fun readTag(
        data: ByteArray,
        start: Int,
    ): Pair<Int, Int>? {
        if (start >= data.size) return null
        var offset = start + 1
        var tag = data[start].toInt() and 0xFF
        if (tag and 0x1F == 0x1F) {
            var continuation: Int
            do {
                if (offset >= data.size || offset - start > 2) return null
                continuation = data[offset++].toInt() and 0xFF
                tag = (tag shl 8) or continuation
            } while (continuation and 0x80 != 0)
        }
        return tag to offset
    }
}
